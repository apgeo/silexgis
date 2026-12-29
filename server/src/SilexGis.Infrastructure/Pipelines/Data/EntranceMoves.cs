// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>Whether the entrance a station is bound to can be moved to the station's place by the caller.</summary>
public enum EntranceMoveOffer
{
    Available,

    /// <summary>The survey is placed in no coordinate system.</summary>
    NotGeoreferenced,

    /// <summary>The station is not in the published model.</summary>
    StationGone,

    /// <summary>The caller may not edit the entrance, or for the main one the cave, or not place it exactly.</summary>
    NoRight,
}

/// <summary>A place on the earth, in degrees, with its altitude in metres when known.</summary>
public sealed record EntrancePlace(double Longitude, double Latitude, decimal? AltitudeM);

/// <summary>What moving an entrance to the survey's place would change.</summary>
/// <param name="EntranceId">The entrance.</param>
/// <param name="EntranceName">Its name.</param>
/// <param name="IsMain">It is the cave's main one, so the cave moves with it.</param>
/// <param name="From">Where the register has it.</param>
/// <param name="To">Where the survey has it.</param>
/// <param name="DistanceM">Between the two, on the ground.</param>
/// <param name="Epsg">The coordinate system the survey is placed in; null when the compile gave no number.</param>
/// <param name="Far">Further than a survey's fix ordinarily is off: asked about a second time.</param>
/// <param name="Seen">Names these two places; a move carries it back, and is refused when either changed.</param>
public sealed record EntranceMove(
    Guid EntranceId, string? EntranceName, bool IsMain, EntrancePlace From, EntrancePlace To, double DistanceM, int? Epsg, bool Far, string Seen);

/// <summary>
/// Moving an entrance to where a linked repository's survey has it: said first, then done when a
/// person who saw both places says so. The one act on the survey's data that changes where something
/// of the register is.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only a person does it, each time.</b> No reading, publication or pipeline file reaches this; a
/// new survey changes nothing until somebody moves the entrance again.
/// </para>
/// <para>
/// <b>It is an edit of the entrance.</b> Who may do it is the entrances' own rule
/// (<see cref="EntranceRights"/>), with the exact place of the entrance, and for the main entrance —
/// which moves the cave — the cave's too. It is written as the entrances' form writes a place: the
/// point, its altitude, the cave's own point after it. The history says it came from the survey.
/// </para>
/// <para>
/// <b>The two places are answered to nobody else.</b> They are the only coordinates any answer about
/// the survey's data carries, and every rule above is asked before either is read.
/// </para>
/// </remarks>
public static class EntranceMoves
{
    /// <summary>The right a refused move lacks: editing the entrance.</summary>
    public const string NeedsEntrance = "entrance";

    /// <summary>What the move of one bound entrance station would change, or why it is not the caller's to make.</summary>
    public static async Task<(EntranceMove? Move, SurveyActRefusal? Refusal)> PreviewAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineProject project,
        Guid bindingId,
        CancellationToken ct)
    {
        var (found, refusal) = await FindAsync(db, access, protection, ctx, project, bindingId, ct);
        return (found?.Move, refusal);
    }

    /// <summary>
    /// Moves the entrance. <paramref name="seen"/> is what the preview answered: a place that
    /// changed since is refused, so nobody confirms one move and makes another.
    /// </summary>
    public static async Task<SurveyActRefusal?> MoveAsync(
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        IChangeContext changes,
        AccessContext ctx,
        PipelineProject project,
        Guid bindingId,
        string seen,
        bool confirmFar,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(project);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PipelineStationBindingsSql.LockAsync(db, bindingId, ct);
        var ids = await (
                from binding in db.PipelineStationBindings.AsNoTracking()
                where binding.Id == bindingId && binding.PipelineProjectId == project.Id
                join entrance in db.CaveEntrances.AsNoTracking() on binding.FeatureId equals (Guid?)entrance.Id
                select new { entrance.Id, entrance.CaveFeatureId })
            .FirstOrDefaultAsync(ct);
        if (ids is not null)
        {
            // The cave, then its entrance, as every write that reaches both takes them; every rule and
            // both places are read after, on the rows the write will land on.
            await PipelineStationBindingsSql.LockFeatureAsync(db, ids.CaveFeatureId, ct);
            await PipelineStationBindingsSql.LockFeatureAsync(db, ids.Id, ct);
        }

        var (found, refusal) = await FindAsync(db, access, protection, ctx, project, bindingId, ct);
        if (found is not { } it)
        {
            return refusal;
        }

        if (!string.Equals(it.Move.Seen, seen, StringComparison.Ordinal))
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.StateChanged);
        }

        if (it.Move.Far && !confirmFar)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.PositionImplausible);
        }

        changes.Begin(ChangeSource.Survey);
        var to = it.Move.To;
        it.Entrance.Feature.Geom = new Point(to.AltitudeM is { } z
            ? new CoordinateZ(to.Longitude, to.Latitude, (double)z)
            : new Coordinate(to.Longitude, to.Latitude)) { SRID = 4326 };
        it.Entrance.Altitude = to.AltitudeM;

        // The survey's place for it, not a measurement of the entrance itself.
        it.Entrance.PositionQuality = PositionQuality.Unknown;
        await writer.SyncCaveMirrorAsync(it.Entrance.CaveFeatureId, ct);
        SurveyBindings.Audit(db, project, ctx.UserId, "station", bindingId, SurveyAct.Move);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>
    /// For each entrance bound to a station of a cave: whether the caller may edit it, place it and,
    /// for the main one, edit the cave — what the list says so a page offers only what is accepted.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> MovableAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        Guid caveId,
        IReadOnlyCollection<Guid> entranceIds,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(protection);
        var cave = entranceIds.Count == 0
            ? null
            : await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId && f.DeletedAt == null, ct);
        if (cave is null)
        {
            return new HashSet<Guid>();
        }

        var entrances = await db.CaveEntrances.AsNoTracking().Include(e => e.Feature)
            .Where(e => e.CaveFeatureId == caveId && entranceIds.Contains(e.Id) && e.Feature.DeletedAt == null)
            .ToListAsync(ct);
        var exact = await protection.ExactViewIdsAsync(ctx, [caveId, .. entrances.Select(e => e.Id)], ct);
        var movable = new HashSet<Guid>();
        foreach (var entrance in entrances.Where(e => exact.Contains(e.Id)))
        {
            var write = await EntranceRights.DecideAsync(access, ctx, AccessAction.Write, entrance.Feature, cave, ct: ct);
            if (write.Allowed && (!entrance.IsMain || (write.ReachesCave && exact.Contains(caveId))))
            {
                movable.Add(entrance.Id);
            }
        }

        return movable;
    }

    private sealed record Found(CaveEntrance Entrance, EntranceMove Move);

    private static async Task<(Found? Found, SurveyActRefusal? Refusal)> FindAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineProject project,
        Guid bindingId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        var row = await db.PipelineStationBindings.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == bindingId && b.PipelineProjectId == project.Id && b.Kind == PipelineStationKind.Entrance, ct);
        if (row is null)
        {
            return (null, new SurveyActRefusal(404, DataOutCodes.Data.NotFound));
        }

        if (row.State != PipelineEvidenceState.Bound || row.FeatureId is null)
        {
            return (null, new SurveyActRefusal(409, DataOutCodes.Data.StateChanged));
        }

        var entrance = await db.CaveEntrances.Include(e => e.Feature).FirstOrDefaultAsync(e => e.Id == row.FeatureId, ct);
        var cave = entrance is null ? null : await db.Features.FirstOrDefaultAsync(f => f.Id == entrance.CaveFeatureId, ct);
        if (entrance is null || cave is null || entrance.Feature.DeletedAt is not null || cave.DeletedAt is not null
            || !(await EntranceRights.DecideAsync(access, ctx, AccessAction.Read, entrance.Feature, cave, ct: ct)).Allowed)
        {
            return (null, new SurveyActRefusal(404, "entrance.not_found"));
        }

        var write = await EntranceRights.DecideAsync(access, ctx, AccessAction.Write, entrance.Feature, cave, ct: ct);
        if (!write.Allowed)
        {
            return (null, new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, NeedsEntrance));
        }

        if (entrance.IsMain && !write.ReachesCave)
        {
            return (null, new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, StationBindings.NeedsCave));
        }

        var exact = await protection.ExactViewIdsAsync(ctx, [entrance.Id, cave.Id], ct);
        if (!exact.Contains(entrance.Id) || (entrance.IsMain && !exact.Contains(cave.Id)))
        {
            return (null, new SurveyActRefusal(403, "entrance.location_forbidden"));
        }

        // The entrance may have been given to another cave since it was bound: it is not this survey's then.
        if (await PipelineCaves.CaveOfTargetAsync(db, project, row.TargetId, ct) != cave.Id)
        {
            return (null, new SurveyActRefusal(409, DataOutCodes.Data.WrongCave));
        }

        var live = (await PipelineReleases.LiveAsync(db, project.Id, ct)).FirstOrDefault(l => l.TargetId == row.TargetId);
        var figures = live is null
            ? null
            : await db.PipelineReleases.AsNoTracking().Where(r => r.Id == live.ReleaseId).Select(r => r.Figures).FirstAsync(ct);
        if (!StationBindings.Georeferenced(figures, row.TargetId))
        {
            return (null, new SurveyActRefusal(409, DataOutCodes.Data.NotGeoreferenced));
        }

        var state = await db.PipelineDataStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.PipelineProjectId == project.Id && s.TargetId == row.TargetId, ct);
        var evidence = await StationBindings.StateAsync(db, project.Id, row.TargetId, state, ct);
        var station = row.Present && !evidence.ModelGone && evidence.ModelId is { } modelId
            ? await db.SurveyStations.AsNoTracking()
                .Where(s => s.SurveyModelId == modelId && s.Name == row.StationName)
                .Select(s => s.Position)
                .FirstOrDefaultAsync(ct)
            : null;
        if (station is null || entrance.Feature.Geom is not Point old
            || await PipelineStationBindingsSql.DistanceToAsync(db, evidence.ModelId!.Value, row.Id, entrance.Id, ct) is not { } metres)
        {
            return (null, new SurveyActRefusal(409, DataOutCodes.Data.StationGone));
        }

        var from = new EntrancePlace(old.X, old.Y, entrance.Altitude);
        var to = new EntrancePlace(station.X, station.Y, double.IsFinite(station.Z) ? (decimal)Math.Round(station.Z, 2) : null);
        return (new Found(entrance, new EntranceMove(
            entrance.Id, entrance.Feature.Name, entrance.IsMain, from, to, metres, Epsg(figures, row.TargetId),
            metres > StationBindingRules.FarMetres, Stamp(from, to))), null);
    }

    /// <summary>The number of the coordinate system the release says the target's survey is placed in.</summary>
    private static int? Epsg(string? figures, string targetId)
    {
        using var document = JsonDocument.Parse(figures ?? "{}");
        return document.RootElement.TryGetProperty(targetId, out var target)
            && target.TryGetProperty("epsg", out var epsg) && epsg.ValueKind == JsonValueKind.Number && epsg.TryGetInt32(out var number)
                ? number
                : null;
    }

    /// <summary>A name for the two places that changes when either does.</summary>
    private static string Stamp(EntrancePlace from, EntrancePlace to)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{from.Longitude:R}|{from.Latitude:R}|{from.AltitudeM}|{to.Longitude:R}|{to.Latitude:R}|{to.AltitudeM}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}
