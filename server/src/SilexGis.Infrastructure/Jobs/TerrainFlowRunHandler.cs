// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Payload contract for <see cref="ProcessingJobKinds.TerrainFlowRun"/> jobs: the key of the row and nothing else.</summary>
public sealed record TerrainFlowRunPayload(Guid TerrainFlowResultId);

/// <summary>
/// Runs one water-flow analysis: puts the elevation of an area together, has the analysis program
/// work out where water runs over it, and writes the pictures and directions beside the row.
/// </summary>
/// <remarks>
/// The area is read as the account that asked for the run, with that account's rights as they are
/// when the run starts: one that has meanwhile lost the terrain or the area gets a failed run and
/// no pictures. Not retried, since a run is asked for by somebody watching it and is cheap to ask
/// for again.
/// </remarks>
public sealed class TerrainFlowRunHandler(
    SilexGisDbContext db,
    TerrainWorkspace workspace,
    TerrainRasterIndex rasters,
    TerrainAreaElevation elevation,
    TerrainFlowAnalysis analysis,
    CavePotentialRasterWriter writer,
    FeatureProtection protection,
    ILogger<TerrainFlowRunHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.TerrainFlowRun;

    /// <summary>The file one picture of a run is written as, inside the run's own directory.</summary>
    public static string PictureFileName(TerrainFlowProduct product) => TerrainFlowProducts.NameOf(product) + ".tif";

    /// <summary>A run given up by the queue stops reading "computing".</summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<TerrainFlowRunPayload>(job) is not { } payload)
        {
            return;
        }

        await db.TerrainFlowResults
            .Where(r => r.Id == payload.TerrainFlowResultId
                && r.Status == TerrainFlowResultStatus.Computing
                && r.ProcessingJobId == job.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, TerrainFlowResultStatus.Failed)
                .SetProperty(r => r.ErrorCode, TerrainFlowFailures.Failed)
                .SetProperty(r => r.Message, AbandonedJob.Reason), ct);
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);

        var payload = JsonSerializer.Deserialize<TerrainFlowRunPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty water-flow payload.");

        var row = await db.TerrainFlowResults.FirstOrDefaultAsync(r => r.Id == payload.TerrainFlowResultId, ct);
        if (row is null || row.Status == TerrainFlowResultStatus.Ready)
        {
            // Asked for and then deleted, or already computed by an earlier delivery of this job.
            return;
        }

        row.Status = TerrainFlowResultStatus.Computing;
        row.ProcessingJobId = job.Id;
        row.ErrorCode = null;
        row.Message = null;
        await db.SaveChangesAsync(ct);

        try
        {
            await ComputeAsync(row, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e)
        {
            foreach (var entry in db.ChangeTracker.Entries().ToList())
            {
                if (entry.State is EntityState.Modified)
                {
                    entry.CurrentValues.SetValues(entry.OriginalValues);
                    entry.State = EntityState.Unchanged;
                }
            }

            row.Status = TerrainFlowResultStatus.Failed;
            (row.ErrorCode, row.Message) = e is TerrainFlowException named
                ? (named.Code, named.Message)
                : (TerrainFlowFailures.Failed, "The water flow could not be computed.");
            if (e is TerrainFlowException { LogTail: { Length: > 0 } tail })
            {
                // For whoever runs the server: it can name paths, so it is never on the row.
                logger.LogWarning(
                    "Water-flow run {Id} failed: {Tail}", row.Id, tail.Length > 2000 ? tail[^2000..] : tail);
            }

            try
            {
                // Uncancelled on purpose: a run stopped part way must still leave a row that says so.
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The row was deleted while the run computed: there is nothing left to mark.
            }
            finally
            {
                workspace.RemoveFlowResult(row.Id);
            }

            throw;
        }
    }

    private async Task ComputeAsync(TerrainFlowResult row, CancellationToken ct)
    {
        var ctx = await AccessContextResolver.ResolveAsync(db, row.RequestedByUserId, ct);
        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            throw new TerrainFlowException(
                TerrainFlowFailures.AccessChanged, "The account this was asked by may no longer read the terrain.");
        }

        var outline = await protection.ScopeGeometryAsync(ctx, row.AreaFeatureId, ct)
            ?? throw new TerrainFlowException(
                TerrainFlowFailures.AccessChanged, "The account this was asked by may no longer use that area.");

        var box = outline.EnvelopeInternal;
        var grid = StudyArea.IsOutline(outline)
            ? TerrainFlowRules.Grid(box.MinX, box.MinY, box.MaxX, box.MaxY, row.CellMeters, row.MarginMeters).Grid
            : null;
        if (grid is null)
        {
            throw new TerrainFlowException(
                TerrainFlowFailures.AreaUnusable, "The area is no longer an outline that can be covered at that cell size.");
        }

        var buildId = await db.TerrainBuilds.AsNoTracking()
            .Where(b => b.IsActive)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct)
            ?? throw new TerrainFlowException(
                TerrainFlowFailures.NoElevation, "The installation holds no elevation over that area.");
        var coverage = await rasters.CoverageForAsync(buildId, ct);

        var directory = workspace.FlowResultFor(row.Id);
        Directory.CreateDirectory(directory);

        // A directory for each of the two steps: the second is read by another program, which may
        // run as an account of its own and is meant to find heights in it and nothing else.
        var joining = Path.Combine(directory, ".ground");
        var run = Path.Combine(directory, ".run");
        long size = 0;
        try
        {
            // What a run stopped part way left behind would stand in this one's way.
            Discard(joining);
            Discard(run);
            Directory.CreateDirectory(joining);
            Directory.CreateDirectory(run);
            var ground = elevation.Read(coverage, grid, joining);
            ct.ThrowIfCancellationRequested();
            var surfaces = await analysis.ComputeAsync(grid, ground.Heights, row.Depressions, row.ShallowMeters, run, ct);

            var inside = EvidenceSurfaces.Inside(grid, outline);
            var directions = new TerrainFlowDirections(grid, surfaces.Directions);
            var edgeFed = directions.EdgeFed();
            var products = new List<TerrainFlowProductSummary>();
            foreach (var (product, values) in Pictures(grid, surfaces))
            {
                ct.ThrowIfCancellationRequested();
                TerrainFlowSurfaces.KeepInside(values, inside);
                products.Add(TerrainFlowSurfaces.Summarise(product, values));
                size += writer.Write(Path.Combine(directory, PictureFileName(product)), grid, values, classes: false).SizeBytes;
            }

            if (products[0].Cells == 0)
            {
                throw new TerrainFlowException(
                    TerrainFlowFailures.NoElevation, "The installation holds no elevation over that area.");
            }

            var cells = Path.Combine(directory, TerrainFlowStore.FileName);
            await TerrainFlowStore.WriteAsync(cells, new TerrainFlowCells(surfaces.Directions, surfaces.Upslope), ct);
            size += new FileInfo(cells).Length;

            row.Summary = TerrainFlowSummary.Serialize(new TerrainFlowSummary(
                inside.Count(i => i),
                inside.Where((within, cell) => within && edgeFed[cell]).Count(),
                directions.SinksIn(inside),
                ground.SourceMeters,
                analysis.ToolVersion,
                products));
        }
        finally
        {
            Discard(joining);
            Discard(run);
        }

        row.TerrainBuildId = buildId;
        (row.West, row.South, row.East, row.North) = (grid.West, grid.South, grid.East, grid.North);
        (row.Columns, row.Rows) = (grid.Columns, grid.Rows);
        row.SizeBytes = size;
        row.ComputedAt = DateTimeOffset.UtcNow;
        row.Status = TerrainFlowResultStatus.Ready;
    }

    /// <summary>The pictures of a run, made one at a time so only one is held beside what they are made from.</summary>
    private static IEnumerable<(TerrainFlowProduct Product, float[] Values)> Pictures(
        EvidenceGrid grid, TerrainFlowSurfaceSet surfaces)
    {
        yield return (TerrainFlowProduct.Accumulation, TerrainFlowSurfaces.LogArea(surfaces.Upslope, grid.CellMeters));
        yield return (
            TerrainFlowProduct.Wetness,
            TerrainFlowSurfaces.Wetness(surfaces.Upslope, surfaces.SlopeDegrees, grid.CellMeters));
        yield return (TerrainFlowProduct.PlanCurvature, TerrainFlowSurfaces.Curvature(surfaces.PlanCurvature));
        yield return (TerrainFlowProduct.ProfileCurvature, TerrainFlowSurfaces.Curvature(surfaces.ProfileCurvature));
    }

    private static void Discard(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Goes with the run's own folder when the run is deleted.
        }
    }
}
