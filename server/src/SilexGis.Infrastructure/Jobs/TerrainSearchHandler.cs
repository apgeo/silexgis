// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;
using SilexGis.Infrastructure.TerrainSearches;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Payload contract for <see cref="ProcessingJobKinds.TerrainSearch"/> jobs.</summary>
/// <param name="WorkingSrid">
/// The installation's projected system when the search was asked for. A setting of the application
/// and not of the search, carried because the outlines are measured here.
/// </param>
public sealed record TerrainSearchPayload(Guid TerrainSearchId, int WorkingSrid);

/// <summary>
/// Searches the elevation of one area for closed depressions, or for signs of cave entrances, and
/// writes what it finds as candidates to be reviewed.
/// </summary>
/// <remarks>
/// It reads as the account that asked, with that account's rights looked up when it starts: one
/// that has meanwhile lost the terrain or the area gets a failed search. Not retried — somebody is
/// watching it, and its failures are nearly always about the area or the elevation, which a second
/// attempt would only repeat.
/// </remarks>
public sealed class TerrainSearchHandler(
    SilexGisDbContext db,
    TerrainWorkspace workspace,
    TerrainRasterIndex rasters,
    CavePotentialEvidenceBuilder evidence,
    GroundFilling filling,
    TerrainCandidateFinder finder,
    FeatureProtection protection) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.TerrainSearch;

    /// <summary>A search given up by the queue stops reading "computing".</summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<TerrainSearchPayload>(job) is not { } payload)
        {
            return;
        }

        await db.TerrainSearches
            .Where(s => s.Id == payload.TerrainSearchId
                && s.Status == TerrainSearchStatus.Computing
                && s.ProcessingJobId == job.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, TerrainSearchStatus.Failed)
                .SetProperty(r => r.ErrorCode, TerrainSearchFailures.Failed)
                .SetProperty(r => r.Message, AbandonedJob.Reason), ct);
        workspace.RemoveTerrainSearchRun(payload.TerrainSearchId);
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<TerrainSearchPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty terrain-search payload.");

        var search = await db.TerrainSearches.FirstOrDefaultAsync(s => s.Id == payload.TerrainSearchId, ct);
        if (search is null || search.Status == TerrainSearchStatus.Ready)
        {
            // Asked for and then deleted, or already done by an earlier delivery of this job.
            return;
        }

        search.Status = TerrainSearchStatus.Computing;
        search.ProcessingJobId = job.Id;
        search.ErrorCode = null;
        search.Message = null;
        await db.SaveChangesAsync(ct);

        try
        {
            await SearchAsync(search, payload.WorkingSrid, ct);
        }
        catch (Exception e)
        {
            foreach (var entry in db.ChangeTracker.Entries().ToList())
            {
                if (entry.State is EntityState.Added)
                {
                    entry.State = EntityState.Detached;
                }
                else if (entry.State is EntityState.Modified)
                {
                    entry.CurrentValues.SetValues(entry.OriginalValues);
                    entry.State = EntityState.Unchanged;
                }
            }

            search.Status = TerrainSearchStatus.Failed;
            (search.ErrorCode, search.Message) = e is TerrainSearchException named
                ? (named.Code, named.Message)
                : (TerrainSearchFailures.Failed, "The ground could not be searched.");
            try
            {
                // Uncancelled on purpose: a search stopped part way must still leave a row that says so.
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The row was deleted while the search ran: there is nothing left to mark.
            }

            throw;
        }
        finally
        {
            workspace.RemoveTerrainSearchRun(search.Id);
        }
    }

    private async Task SearchAsync(TerrainSearch search, int workingSrid, CancellationToken ct)
    {
        var ctx = await AccessContextResolver.ResolveAsync(db, search.RequestedByUserId, ct);
        var outline = TerrainSearchAccess.MayAsk(ctx)
            ? await protection.ScopeGeometryAsync(ctx, search.AreaFeatureId, ct)
            : null;
        if (outline is null)
        {
            throw new TerrainSearchException(
                TerrainSearchFailures.AccessChanged,
                "The account this was asked by may no longer read the terrain or use that area.");
        }

        var parameters = TerrainSearchParameters.Deserialize(search.Parameters);
        if (TerrainSearchRules.ParametersProblem(search.Kind, parameters) is { } problem)
        {
            throw new TerrainSearchException(TerrainSearchFailures.Failed, problem);
        }

        var box = outline.EnvelopeInternal;
        var grid = StudyArea.IsOutline(outline)
            ? TerrainSearchRules.GridOver(box.MinX, box.MinY, box.MaxX, box.MaxY, search.CellMeters)
            : null;
        if (grid is null)
        {
            throw new TerrainSearchException(
                TerrainSearchFailures.AreaUnusable,
                "The area is no longer an outline that can be searched at that cell size.");
        }

        var source = await SearchedElevation.ReadAsync(db, rasters, box.MinX, box.MinY, box.MaxX, box.MaxY, ct)
            ?? throw NoElevation();
        if (search.Kind == TerrainSearchKind.Entrances && !source.ShowsEntrances)
        {
            throw new TerrainSearchException(
                TerrainSearchFailures.TooCoarse,
                "The elevation in use is too coarse for an entrance to show in it, or does not say how fine it is.");
        }

        var built = (await evidence.BuildAsync(ctx, grid, [EvidenceLayers.Elevation], ct))[0];
        if (built.Values is not { } elevation || Array.TrueForAll(elevation, float.IsNaN))
        {
            throw NoElevation();
        }

        var ground = await filling.FillAsync(
            workspace.NewTerrainSearchRun(search.Id),
            grid,
            elevation,
            withDrainage: search.Kind == TerrainSearchKind.Entrances,
            ct);
        var (kept, found) = await finder.FindAsync(
            search, parameters!, grid, elevation, ground, EvidenceSurfaces.Inside(grid, outline), workingSrid, ct);

        db.TerrainCandidates.AddRange(kept);
        search.TerrainBuildId = built.Terrain?.BuildId ?? source.BuildId;
        search.ResolutionM = source.ResolutionM;
        search.ResolutionStated = source.Stated;
        search.ToolVersion = ground.ToolVersion;
        search.FoundCount = found;
        search.ComputedAt = DateTimeOffset.UtcNow;
        search.Status = TerrainSearchStatus.Ready;
        await db.SaveChangesAsync(ct);
    }

    private static TerrainSearchException NoElevation() => new(
        TerrainSearchFailures.NoElevation, "There is no elevation over that area.");
}
