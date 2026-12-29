// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>Which of the two station kinds a target's survey is read for.</summary>
public sealed record StationKindsAsked(bool Entrances, bool Leads)
{
    public bool Any => Entrances || Leads;

    public bool Asks(PipelineStationKind kind) => kind == PipelineStationKind.Entrance ? Entrances : Leads;
}

/// <summary>Where a target's station evidence stands: the model it was taken from and whether that model is still published.</summary>
/// <param name="ModelId">The model the evidence was taken from; null before it was taken.</param>
/// <param name="FromOutput">The output that model is published as now; null when it is not.</param>
/// <param name="ModelGone">The evidence's model is no longer published for the target.</param>
/// <param name="Unnamed">Flagged stations of that model with no name of their own, left out.</param>
/// <param name="OtherOutputs">The outputs the target's other live models are published as, which the evidence may be taken from instead.</param>
public sealed record StationEvidenceState(Guid? ModelId, string? FromOutput, bool ModelGone, int Unnamed, IReadOnlyList<string> OtherOutputs);

/// <summary>A flagged station as the stations' list answers it: the row, and what was found near it.</summary>
/// <param name="Binding">The row.</param>
/// <param name="SurveyPath">The survey the station belongs to, as the model spells it.</param>
/// <param name="Present">The station carries its flag in the evidence's model, and that model is published.</param>
/// <param name="Verdict">For an open row of a placed survey: what the station most likely is.</param>
/// <param name="NearestId">The nearest thing of its kind the caller may place, for an open row; the bound thing for a bound one.</param>
/// <param name="DistanceM">The distance to <paramref name="NearestId"/>, whole metres.</param>
/// <param name="CaveDistanceM">The distance to the cave's own point, whole metres.</param>
/// <param name="Move">For a station bound to an entrance: whether the caller can move the entrance to it, or why not.</param>
public sealed record StationRow(
    PipelineStationBinding Binding, string? SurveyPath, bool Present, StationVerdict? Verdict, Guid? NearestId, int? DistanceM, int? CaveDistanceM,
    EntranceMoveOffer? Move);

/// <summary>
/// The entrance and lead stations of a linked repository's survey, and the leads drawn on its maps:
/// taking the stations from a target's
/// published model, comparing them with what the register holds, and the acts that bind one to an
/// entrance or a continuation point, or make one there.
/// </summary>
/// <remarks>
/// <para>
/// <b>No position crosses this class's answers.</b> A station's place reaches an entrance or a
/// point only inside the database's own row copy, from <c>survey_stations</c> to the writer; what
/// is answered is names, ids and whole metres.
/// </para>
/// <para>
/// <b>Nothing here moves what the register holds.</b> A station bound to an entrance placed
/// elsewhere keeps the entrance where the register has it, until a person moves it
/// (<see cref="EntranceMoves"/>); a lead's state is the feature's, set
/// once when it is made and never written by a later reading.
/// </para>
/// </remarks>
public static class StationBindings
{
    /// <summary>The right a refused act lacks: changing the cave.</summary>
    public const string NeedsCave = "cave";

    /// <summary>The entrance kind a station made an entrance is written as.</summary>
    public const string EntranceTypeCode = "natural";

    /// <summary>The kinds of a target's survey read for people to bind, by its live release; null when it publishes no data.</summary>
    public static async Task<StationKindsAsked?> AskedAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var live = (await PipelineReleases.LiveAsync(db, projectId, ct)).FirstOrDefault(l => l.TargetId == targetId);
        if (live is null || !(await PipelineDataReads.DataOutputsAsync(db, live.ReleaseId, ct)).TryGetValue(targetId, out var output))
        {
            return null;
        }

        var kinds = output.Bind.Kinds();
        return new StationKindsAsked(kinds.Contains("entrances"), kinds.Contains("leads"));
    }

    /// <summary>Whether the target's live release says its survey is placed in a coordinate system.</summary>
    public static async Task<bool> GeoreferencedAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var live = (await PipelineReleases.LiveAsync(db, projectId, ct)).FirstOrDefault(l => l.TargetId == targetId);
        if (live is null)
        {
            return false;
        }

        var figures = await db.PipelineReleases.AsNoTracking().Where(r => r.Id == live.ReleaseId).Select(r => r.Figures).FirstAsync(ct);
        return Georeferenced(figures, targetId);
    }

    /// <summary>Whether a release's figures say the target's survey is placed in a coordinate system.</summary>
    public static bool Georeferenced(string? figures, string targetId)
    {
        if (string.IsNullOrEmpty(figures))
        {
            return false;
        }

        using var document = JsonDocument.Parse(figures);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty(targetId, out var target) || target.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return (target.TryGetProperty("georeferenced", out var flag) && flag.ValueKind == JsonValueKind.True)
            || (target.TryGetProperty("epsg", out var epsg) && epsg.ValueKind == JsonValueKind.Number);
    }

    /// <summary>
    /// After <paramref name="modelId"/>'s reading ended well, for a target whose live model slot
    /// names it: takes the target's station evidence from it when the reading is allowed and asks
    /// for entrances or leads — the first time only from the model the target's data is read against
    /// (a Loch model before a Survex one); after that only from the model it was taken from. When the
    /// evidence's own model is no longer published, its rows are marked not present and nothing is
    /// taken from the other model: its names may be spelled otherwise, and a person decides.
    /// Answers whether evidence was taken.
    /// </summary>
    public static async Task<bool> RefreshForModelAsync(
        SilexGisDbContext db, Guid projectId, string targetId, Guid modelId, DateTimeOffset modelReadAt, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var state = await db.PipelineDataStates.FirstOrDefaultAsync(s => s.PipelineProjectId == projectId && s.TargetId == targetId, ct);
        if (state?.AllowedAt is null || await AskedAsync(db, projectId, targetId, ct) is not { Any: true } kinds)
        {
            return false;
        }

        if (state.StationsModelId is { } kept && kept != modelId)
        {
            if (!(await LiveModelsAsync(db, projectId, targetId, ct)).ContainsKey(kept))
            {
                // The drawn leads are marked with the rest, so their list is read again when the model is back.
                state.DrawnModelId = null;
                await db.SaveChangesAsync(ct);
                await db.PipelineStationBindings
                    .Where(b => b.PipelineProjectId == projectId && b.TargetId == targetId && b.Present)
                    .ExecuteUpdateAsync(set => set.SetProperty(b => b.Present, false).SetProperty(b => b.UpdatedAt, now), ct);
            }

            return false;
        }

        if (state.StationsModelId is null && (await PipelineTargetModels.OfAsync(db, projectId, targetId, ct))?.ModelId != modelId)
        {
            return false;
        }

        await PipelineStationBindingsSql.RefreshAsync(db, projectId, targetId, modelId, kinds.Entrances, kinds.Leads, now, ct);
        state.StationsModelId = modelId;
        state.StationsReadAt = modelReadAt;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Whether the drawn leads of the target's live release were read against the stations' model as last read; true when it makes no list of them.</summary>
    public static async Task<bool> DrawnLeadsReadAsync(SilexGisDbContext db, PipelineDataState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(state);
        return await LiveListAsync(db, state.PipelineProjectId, state.TargetId, ct) is not { } list || DrawnLeadEvidence.IsRead(state, list);
    }

    /// <summary>The list of continuations of the target's live release; null when it makes none.</summary>
    public static async Task<PipelineReleaseOutput?> LiveListAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var live = (await PipelineReleases.LiveAsync(db, projectId, ct)).FirstOrDefault(l => l.TargetId == targetId);
        return live is null ? null : await PipelineDataReads.ContinuationListAsync(db, live.ReleaseId, targetId, ct);
    }

    /// <summary>Where the target's station evidence stands, for the data panel's line.</summary>
    public static async Task<StationEvidenceState> StateAsync(
        SilexGisDbContext db, Guid projectId, string targetId, PipelineDataState? state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (state?.StationsModelId is not { } modelId)
        {
            return new StationEvidenceState(null, null, false, 0, []);
        }

        var live = await LiveModelsAsync(db, projectId, targetId, ct);
        var kinds = await AskedAsync(db, projectId, targetId, ct) ?? new StationKindsAsked(false, false);
        var output = live.GetValueOrDefault(modelId);
        var others = live.Where(m => m.Key != modelId).Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
        return new StationEvidenceState(
            modelId, output, output is null, await PipelineStationBindingsSql.UnnamedAsync(db, modelId, kinds.Entrances, kinds.Leads, ct), others);
    }

    /// <summary>
    /// Takes the target's station evidence from the model published as <paramref name="outputId"/>,
    /// or, with <paramref name="preview"/>, answers how many bound stations that model does not have
    /// and changes nothing. Null when the target has no such model whose reading ended.
    /// </summary>
    public static async Task<int?> TakeFromAsync(
        SilexGisDbContext db, Guid projectId, string targetId, string outputId, bool preview, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var model = await (
                from slot in db.PipelineSlots.AsNoTracking()
                where slot.PipelineProjectId == projectId && slot.TargetId == targetId && slot.OutputId == outputId
                    && slot.Role == PipelineSlotRole.Model && slot.RetiredAt == null
                join m in db.SurveyModels.AsNoTracking() on slot.SurveyModelId equals m.Id
                where m.Status == SurveyModelStatus.Ready && m.ReaderVersion != null
                select new { m.Id, m.UpdatedAt })
            .FirstOrDefaultAsync(ct);
        if (model is null)
        {
            return null;
        }

        var missing = await PipelineStationBindingsSql.BoundMissingFromAsync(db, projectId, targetId, model.Id, ct);
        if (preview)
        {
            return missing;
        }

        var kinds = await AskedAsync(db, projectId, targetId, ct) ?? new StationKindsAsked(false, false);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PipelineStationBindingsSql.LockStateAsync(db, projectId, targetId, ct);
        var state = await db.PipelineDataStates.FirstAsync(s => s.PipelineProjectId == projectId && s.TargetId == targetId, ct);
        await PipelineStationBindingsSql.RefreshAsync(db, projectId, targetId, model.Id, kinds.Entrances, kinds.Leads, now, ct);
        state.StationsModelId = model.Id;
        state.StationsReadAt = model.UpdatedAt;
        if (kinds.Leads && !await DrawnLeadsReadAsync(db, state, ct))
        {
            // The drawn leads name stations of the model before; their list is read again against this one.
            await PipelineDataReads.QueueLiveAsync(db, projectId, [targetId], again: false, ct);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return missing;
    }

    /// <summary>
    /// The rows of a page of the target's stations with what was found near each, for a caller who
    /// passed the link's floor: the nearest thing named only when the caller may place it.
    /// </summary>
    public static async Task<IReadOnlyList<StationRow>> RowsAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineProject project,
        IReadOnlyList<PipelineStationBinding> page,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(page);
        var answer = new List<StationRow>();
        var continuationType = await ContinuationTypeAsync(db, ct);
        foreach (var target in page.GroupBy(b => b.TargetId, StringComparer.Ordinal))
        {
            var dataState = await db.PipelineDataStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.PipelineProjectId == project.Id && s.TargetId == target.Key, ct);
            var evidence = await StateAsync(db, project.Id, target.Key, dataState, ct);
            var cave = await PipelineCaves.CaveOfTargetAsync(db, project, target.Key, ct);
            var georeferenced = await GeoreferencedAsync(db, project.Id, target.Key, ct);
            var found = evidence.ModelId is { } modelId && cave is { } caveId
                ? await NearAsync(db, protection, ctx, modelId, caveId, continuationType, georeferenced, [.. target], ct)
                : new Dictionary<Guid, Near>();
            Guid[] bound = [.. target
                .Where(b => b.Kind == PipelineStationKind.Entrance && b.State == PipelineEvidenceState.Bound && b.FeatureId is not null)
                .Select(b => b.FeatureId!.Value).Distinct()];
            var movable = cave is { } ofCave
                ? await EntranceMoves.MovableAsync(db, access, protection, ctx, ofCave, bound, ct)
                : new HashSet<Guid>();
            foreach (var row in target)
            {
                var near = found.GetValueOrDefault(row.Id);
                var present = row.Present && !evidence.ModelGone;
                answer.Add(new StationRow(
                    row,
                    near?.SurveyPath,
                    present,
                    row.State == PipelineEvidenceState.Open ? near?.Verdict : null,
                    row.State == PipelineEvidenceState.Open ? near?.NearestId : near?.BoundPlaced == true ? row.FeatureId : null,
                    row.State == PipelineEvidenceState.Open ? near?.NearestM : near?.BoundM,
                    near?.CaveM,
                    row.FeatureId is not { } entrance || !bound.Contains(entrance) ? null
                        : !movable.Contains(entrance) ? EntranceMoveOffer.NoRight
                        : !georeferenced ? EntranceMoveOffer.NotGeoreferenced
                        : !present || near?.BoundM is null ? EntranceMoveOffer.StationGone
                        : EntranceMoveOffer.Available));
            }
        }

        return [.. page.Select(b => answer.First(r => r.Binding.Id == b.Id))];
    }

    /// <summary>
    /// Binds, creates, ignores, unbinds or reopens one station of the link's survey. The link's floor
    /// and Edit are the caller's to have asked; <paramref name="mayCreateFeature"/> is the features'
    /// own create rule for a continuation under the cave, asked by the route where that rule lives.
    /// Every other right — the cave's, the entrance's, the bound thing's — is asked here, inside the
    /// act's transaction, by the functions the features' own routes call.
    /// </summary>
    public static async Task<SurveyActRefusal?> ActAsync(
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineProject project,
        Guid bindingId,
        SurveyAct act,
        Guid? featureId,
        string? name,
        bool confirmFar,
        bool mayCreateFeature,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);

        // A creation takes the hierarchy lock first, as the features' own create does: a protection
        // switched on above the cave waits for the new row to commit, or commits first and is seen.
        await using var hierarchy = act == SurveyAct.Create ? await writer.BeginHierarchyWriteAsync(ct) : null;
        await using var tx = hierarchy is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PipelineStationBindingsSql.LockAsync(db, bindingId, ct);
        var row = await db.PipelineStationBindings.FirstOrDefaultAsync(b => b.Id == bindingId && b.PipelineProjectId == project.Id, ct);
        if (row is null)
        {
            return new SurveyActRefusal(404, DataOutCodes.Data.NotFound);
        }

        var from = act switch
        {
            SurveyAct.Unbind => row.State == PipelineEvidenceState.Bound,
            SurveyAct.Reopen => row.State != PipelineEvidenceState.Open,
            _ => row.State == PipelineEvidenceState.Open,
        };
        if (!from)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.StateChanged);
        }

        var state = await db.PipelineDataStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.PipelineProjectId == project.Id && s.TargetId == row.TargetId, ct);
        var evidence = await StateAsync(db, project.Id, row.TargetId, state, ct);
        var caveId = await PipelineCaves.CaveOfTargetAsync(db, project, row.TargetId, ct);
        if (act is SurveyAct.Bind or SurveyAct.Create
            && (!row.Present || evidence.ModelGone || evidence.ModelId is null || caveId is null))
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.StationGone);
        }

        if (act is SurveyAct.Bind or SurveyAct.Create && row.StationName.Length == 0)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.NoStation);
        }

        switch (act)
        {
            case SurveyAct.Bind:
                var bound = await BindAsync(db, protection, ctx, row, evidence.ModelId!.Value, caveId!.Value, featureId, project, ct);
                if (bound is not null)
                {
                    return bound;
                }

                Decide(row, PipelineEvidenceState.Bound, featureId, ctx.UserId, now);
                break;

            case SurveyAct.Create:
                var made = await CreateAsync(
                    db, writer, access, protection, ctx, project, row, evidence.ModelId!.Value, caveId!.Value, name, confirmFar, mayCreateFeature, ct);
                if (made.Refusal is not null)
                {
                    return made.Refusal;
                }

                Decide(row, PipelineEvidenceState.Bound, made.FeatureId, ctx.UserId, now);
                break;

            case SurveyAct.Ignore:
                Decide(row, PipelineEvidenceState.Ignored, null, ctx.UserId, now);
                break;

            default:
                // What it was bound to stays: an entrance or a point is the register's, removed there.
                Decide(row, PipelineEvidenceState.Open, null, ctx.UserId, now);
                break;
        }

        SurveyBindings.Audit(db, project, ctx.UserId, "station", row.Id, act);
        await db.SaveChangesAsync(ct);
        if (hierarchy is not null)
        {
            await hierarchy.CommitAsync(ct);
        }
        else
        {
            await tx!.CommitAsync(ct);
        }

        return null;
    }

    /// <summary>
    /// Whether a station may be bound to <paramref name="featureId"/>: one the caller may read and
    /// place, an entrance of the target's cave for an entrance station, a continuation point under
    /// the cave or under no cave for a lead station, and — for a placed survey — within the binding
    /// reach of the station.
    /// </summary>
    private static async Task<SurveyActRefusal?> BindAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineStationBinding row,
        Guid modelId,
        Guid caveId,
        Guid? featureId,
        PipelineProject project,
        CancellationToken ct)
    {
        var feature = featureId is { } id
            ? await db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .FirstOrDefaultAsync(f => f.Id == id && f.DeletedAt == null, ct)
            : null;
        if (feature is null || !(await protection.ExactViewIdsAsync(ctx, [feature.Id], ct)).Contains(feature.Id))
        {
            return new SurveyActRefusal(404, "feature.not_found");
        }

        var ofTheCave = row.Kind == PipelineStationKind.Entrance
            ? feature.Kind == FeatureKind.CaveEntrance
                && await db.CaveEntrances.AnyAsync(e => e.Id == feature.Id && e.CaveFeatureId == caveId, ct)
            : feature.Kind == FeatureKind.Generic
                && feature.FeatureTypeId == await ContinuationTypeAsync(db, ct)
                && !await db.Features.AnyAsync(
                    c => feature.AncestorIds.Contains(c.Id) && c.Kind == FeatureKind.Cave && c.Id != caveId, ct);
        if (!ofTheCave)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.WrongCave);
        }

        if (await GeoreferencedAsync(db, project.Id, row.TargetId, ct)
            && (await PipelineStationBindingsSql.DistanceToAsync(db, modelId, row.Id, feature.Id, ct) is not { } metres
                || metres > StationBindingRules.BindMetres))
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.WrongCave);
        }

        return null;
    }

    private sealed record Made(SurveyActRefusal? Refusal, Guid? FeatureId);

    /// <summary>
    /// Makes an entrance of the cave, or a continuation point under it, at the station's place, as
    /// the features' own routes make them; the place is copied from the station's row and goes
    /// nowhere else.
    /// </summary>
    private static async Task<Made> CreateAsync(
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        PipelineProject project,
        PipelineStationBinding row,
        Guid modelId,
        Guid caveId,
        string? name,
        bool confirmFar,
        bool mayCreateFeature,
        CancellationToken ct)
    {
        if (!await GeoreferencedAsync(db, project.Id, row.TargetId, ct))
        {
            return new Made(new SurveyActRefusal(409, DataOutCodes.Data.NotGeoreferenced), null);
        }

        var continuationType = await ContinuationTypeAsync(db, ct);
        var near = (await NearAsync(db, protection, ctx, modelId, caveId, continuationType, georeferenced: true, [row], ct)).GetValueOrDefault(row.Id);
        if (near?.Verdict == StationVerdict.Far && !confirmFar)
        {
            return new Made(new SurveyActRefusal(409, DataOutCodes.Data.PositionImplausible), null);
        }

        // A lead is asked as an entrance is: Write on the cave and the cave's exact position, since
        // the point is made under the cave the way an entrance is.
        var lead = row.Kind == PipelineStationKind.Lead;
        var decision = await EntranceCreateGate.DecideAsync(db, access, protection, ctx, caveId, askedMain: lead, ct);
        switch (decision.Refusal)
        {
            case EntranceCreateRefusal.CaveNotFound:
                return new Made(new SurveyActRefusal(404, "cave.not_found"), null);
            case EntranceCreateRefusal.CaveWriteRequired:
                return new Made(new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, NeedsCave), null);
            case EntranceCreateRefusal.LocationForbidden:
                return new Made(new SurveyActRefusal(403, "entrance.location_forbidden"), null);
        }

        if (lead && !mayCreateFeature)
        {
            return new Made(new SurveyActRefusal(403, CreateRules.ForbiddenCode), null);
        }

        var position = await db.SurveyStations.AsNoTracking()
            .Where(s => s.SurveyModelId == modelId && s.Name == row.StationName)
            .Select(s => s.Position)
            .FirstOrDefaultAsync(ct);
        if (position is null)
        {
            return new Made(new SurveyActRefusal(409, DataOutCodes.Data.StationGone), null);
        }

        var altitude = double.IsFinite(position.Z) ? position.Z : (double?)null;
        var point = new Point(altitude is { } z ? new CoordinateZ(position.X, position.Y, z) : new Coordinate(position.X, position.Y)) { SRID = 4326 };
        var label = (name ?? string.Empty).Trim();
        try
        {
            if (lead)
            {
                var feature = new Feature
                {
                    Name = label,
                    Description = row.LeadText,
                    FeatureTypeId = continuationType,
                    Geom = point,
                    Properties = """{"state":"open"}""",
                };
                await writer.CreateInCaveAsync(feature, caveId, ct);
                return new Made(null, feature.Id);
            }

            var typeId = await db.EntranceTypes.AsNoTracking()
                .Where(t => t.Code == EntranceTypeCode).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct);
            if (typeId is null)
            {
                return new Made(new SurveyActRefusal(409, DataOutCodes.Data.StationGone), null);
            }

            var entranceFeature = new Feature { Name = label, Geom = point };
            var entrance = new CaveEntrance
            {
                CaveFeatureId = caveId,
                EntranceTypeId = typeId.Value,
                // Never the main one unless it is the cave's first, which then becomes main by the
                // entrances' own rule.
                IsMain = decision.IsFirst,
                Altitude = altitude is { } h ? (decimal)Math.Round(h, 2) : null,
                // The survey's place for it, not a measurement of the entrance itself.
                PositionQuality = PositionQuality.Unknown,
            };
            await writer.CreateEntranceAsync(entranceFeature, entrance, ct);
            if (entrance.IsMain)
            {
                await writer.SetMainEntranceAsync(caveId, entranceFeature.Id, ct);
            }

            return new Made(null, entranceFeature.Id);
        }
        catch (FeatureWriteException ex)
        {
            return new Made(new SurveyActRefusal(400, ex.Code), null);
        }
    }

    private sealed record Near(
        string? SurveyPath, StationVerdict? Verdict, Guid? NearestId, int? NearestM, int? CaveM, bool BoundPlaced, int? BoundM);

    /// <summary>For each row: its survey, its distance to the cave's point, and the nearest thing of its kind the caller may place.</summary>
    private static async Task<Dictionary<Guid, Near>> NearAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        Guid modelId,
        Guid caveId,
        long continuationType,
        bool georeferenced,
        IReadOnlyList<PipelineStationBinding> rows,
        CancellationToken ct)
    {
        Guid[] ids = [.. rows.Select(r => r.Id)];
        var caves = (await PipelineStationBindingsSql.CaveDistancesAsync(db, modelId, caveId, ids, ct)).ToDictionary(c => c.BindingId);
        var candidates = georeferenced
            ? await PipelineStationBindingsSql.CandidatesAsync(db, modelId, caveId, continuationType, StationBindingRules.BindMetres, ids, ct)
            : [];
        Guid[] seen = [.. candidates.Select(c => c.FeatureId).Concat(rows.Where(r => r.FeatureId is not null).Select(r => r.FeatureId!.Value)).Distinct()];
        var readable = seen.Length == 0
            ? []
            : await db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => seen.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct);
        var placeable = readable.Count == 0 ? [] : await protection.ExactViewIdsAsync(ctx, readable, ct);

        // Several drawn continuations stand at one station, so a point already bound to one of them is
        // near all the others and is none of them.
        var taken = rows.Any(r => r.Source == PipelineStationSource.Drawing)
            ? (await db.PipelineStationBindings.AsNoTracking()
                .Where(b => b.PipelineProjectId == rows[0].PipelineProjectId && b.FeatureId != null && seen.Contains(b.FeatureId.Value))
                .Select(b => b.FeatureId!.Value).ToListAsync(ct)).ToHashSet()
            : [];
        var answer = new Dictionary<Guid, Near>();
        foreach (var row in rows)
        {
            var mine = candidates.Where(c => c.BindingId == row.Id && placeable.Contains(c.FeatureId)
                && (row.Source == PipelineStationSource.Station || c.IsEntrance || !taken.Contains(c.FeatureId))).ToList();
            var ofKind = mine.Where(c => c.IsEntrance == (row.Kind == PipelineStationKind.Entrance)).MinBy(c => c.Distance);
            var entrance = mine.Where(c => c.IsEntrance).MinBy(c => c.Distance);
            var cave = caves.GetValueOrDefault(row.Id);
            var caveM = georeferenced ? cave?.CaveDistance : null;
            var verdict = row.StationName.Length == 0
                ? null
                : StationBindingRules.Classify(row.Kind, ofKind?.Distance, caveM, entrance?.Distance, georeferenced);
            var boundPlaced = row.FeatureId is { } boundId && placeable.Contains(boundId);
            int? boundM = null;
            if (georeferenced && row.FeatureId is { } feature && placeable.Contains(feature))
            {
                boundM = Whole(await PipelineStationBindingsSql.DistanceToAsync(db, modelId, row.Id, feature, ct));
            }

            answer[row.Id] = new Near(
                cave?.SurveyName, verdict, ofKind?.FeatureId, Whole(ofKind?.Distance), Whole(caveM), boundPlaced, boundM);
        }

        return answer;
    }

    private static int? Whole(double? metres) => metres is { } m ? (int)Math.Round(m) : null;

    /// <summary>The live model slots of a target, by model, with the output each is published as.</summary>
    private static async Task<Dictionary<Guid, string>> LiveModelsAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct) =>
        (await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == projectId && s.TargetId == targetId && s.Role == PipelineSlotRole.Model
                && s.RetiredAt == null && s.SurveyModelId != null)
            .Select(s => new { ModelId = s.SurveyModelId!.Value, s.OutputId })
            .ToListAsync(ct))
        .GroupBy(s => s.ModelId)
        .ToDictionary(g => g.Key, g => g.Select(s => s.OutputId).Order(StringComparer.Ordinal).First());

    private static Task<long> ContinuationTypeAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.FeatureTypes.AsNoTracking().Where(t => t.Code == FeatureTypeSeeds.Continuation).Select(t => t.Id).FirstAsync(ct);

    private static void Decide(PipelineStationBinding row, PipelineEvidenceState state, Guid? featureId, Guid binder, DateTimeOffset now)
    {
        row.State = state;
        row.FeatureId = featureId;
        row.DecidedBy = binder;
        row.DecidedAt = now;
    }
}
