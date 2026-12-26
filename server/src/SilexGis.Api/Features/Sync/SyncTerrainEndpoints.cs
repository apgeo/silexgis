// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Api.Features.Sync;

/// <summary>One ground a phone may copy tiles of.</summary>
/// <param name="Id">The build's identifier. A ground made again is another build, with another identifier.</param>
/// <param name="Url">
/// Where its files are, relative to this installation's own address, with a trailing slash:
/// <c>layer.json</c> and the tiles under it.
/// </param>
/// <param name="Version">Derived from the tiles themselves: it differs whenever any tile does.</param>
/// <param name="Bounds">
/// The rectangle holding the ground — west, south, east, north, WGS 84 degrees. It may hold gaps;
/// which tiles exist is what <c>layer.json</c> says.
/// </param>
/// <param name="MaxLevel">
/// The deepest level the tiles really reach anywhere in it; absent for a build checked before this
/// was recorded.
/// </param>
/// <param name="Attribution">The credit its data asks for, as text; absent when none was given.</param>
/// <param name="Licence">The terms its data is held under, as text; absent when none were given.</param>
/// <param name="SurveyHeightOffsetM">
/// Metres to add to a surveyed altitude before drawing it against this ground.
/// </param>
/// <param name="IsDrawn">Whether this installation's own 3D view draws this ground when nobody chooses.</param>
public sealed record SyncTerrainGroundDto(
    Guid Id,
    string Url,
    string Version,
    double[] Bounds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxLevel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Attribution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Licence,
    double SurveyHeightOffsetM,
    bool IsDrawn);

/// <summary>The grounds this installation has made and serves, newest first.</summary>
public sealed record SyncTerrainDto(IReadOnlyList<SyncTerrainGroundDto> Grounds);

/// <summary>
/// The elevation models a phone may keep for use without a network. The tiles are plain files the
/// web server hands out; this route only names them.
/// </summary>
/// <remarks>
/// <para>
/// Answered to any account, like the list the 3D scene switches between: a build's rectangle is
/// drawn on a world map by an administrator and says nothing about any cave, and its tiles are
/// already readable by whoever can reach the site.
/// </para>
/// <para>
/// Only builds made here are named. A pyramid an operator mounted and named in the configuration is
/// not: nothing here can read its version, its extent or its licence, and a phone could not tell
/// when its copy had gone stale.
/// </para>
/// </remarks>
public static class SyncTerrainEndpoints
{
    public static void MapSyncTerrainEndpoints(this RouteGroupBuilder sync)
    {
        sync.MapGet("/terrain", ListAsync)
            .WithName("syncTerrain")
            .WithSummary("The grounds of this installation whose tiles a phone may copy.");
    }

    /// <summary>Whether there is any ground to name — what decides that the part is announced.</summary>
    internal static async Task<bool> AnyAsync(SilexGisDbContext db, TerrainWorkspace workspace, CancellationToken ct)
    {
        var ids = await db.TerrainBuilds.AsNoTracking()
            .Where(b => b.PyramidVersion != null && b.PyramidVersion != "")
            .Select(b => b.Id)
            .ToListAsync(ct);
        return ids.Any(workspace.HasPublishedPyramid);
    }

    private static async Task<Results<Ok<SyncTerrainDto>, UnauthorizedHttpResult>> ListAsync(
        SilexGisDbContext db,
        TerrainWorkspace workspace,
        IOptions<TerrainOptions> terrainOptions,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is null)
        {
            return TypedResults.Unauthorized();
        }

        var builds = await db.TerrainBuilds.AsNoTracking()
            .OrderByDescending(b => b.FinishedAt ?? b.CreatedAt).ThenByDescending(b => b.Id)
            .Select(b => new
            {
                b.Id,
                b.BaseBuildId,
                b.Extent,
                b.PyramidVersion,
                b.AchievedMaxDepth,
                b.HeightDatum,
                b.GeoidHeightM,
                b.IsActive,
                Sources = db.TerrainBuildSources
                    .Where(s => s.TerrainBuildId == b.Id)
                    .OrderBy(s => s.Id)
                    .Select(s => new { s.Attribution, s.Licence })
                    .ToList(),
            })
            .ToListAsync(ct);
        var byId = builds.ToDictionary(b => b.Id);

        // An extension's own rectangle is only what was added to its base, while its tiles are the
        // base's too, so the ground it holds is followed back through every build it grew from.
        Envelope GroundOf(Guid id)
        {
            var box = new Envelope();
            var seen = new HashSet<Guid>();
            for (Guid? at = id; at is { } step && seen.Add(step) && byId.TryGetValue(step, out var build); at = build.BaseBuildId)
            {
                box.ExpandToInclude(build.Extent.EnvelopeInternal);
            }

            return box;
        }

        // Checked whole, and still where the web server reads it from. The row alone is not enough
        // for a phone: a restored database can name pyramids whose files were never restored.
        var grounds = builds
            .Where(b => !string.IsNullOrEmpty(b.PyramidVersion) && workspace.HasPublishedPyramid(b.Id))
            .Select(b =>
            {
                var url = TerrainPyramid.PublishedUrl(b.Id);
                var box = GroundOf(b.Id);
                return new SyncTerrainGroundDto(
                    b.Id,
                    url,
                    b.PyramidVersion!,
                    [box.MinX, box.MinY, box.MaxX, box.MaxY],
                    b.AchievedMaxDepth,
                    TerrainPyramidCheck.CreditFrom(b.Sources.Select(s => s.Attribution)),
                    TerrainPyramidCheck.LicenceFrom(b.Sources.Select(s => ((string?)s.Attribution, s.Licence))),
                    GeoidOffset.SurveyToSceneOffsetM(b.HeightDatum, b.GeoidHeightM),
                    b.IsActive && terrainOptions.Value.LeavesTheChoiceTo(url));
            })
            .ToList();

        return TypedResults.Ok(new SyncTerrainDto(grounds));
    }
}
