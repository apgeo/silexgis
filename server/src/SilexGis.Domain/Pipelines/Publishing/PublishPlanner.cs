// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>Whether a target's publication writes the survey's length and depth into its cave's record.</summary>
/// <param name="Length">The surveyed length is written.</param>
/// <param name="Depth">The depth is written.</param>
public sealed record CaveRecordAsk(bool Length, bool Depth)
{
    public static CaveRecordAsk Keep { get; } = new(false, false);
}

/// <summary>
/// A file taken into the file store for one action of a publication: the action it was taken for
/// and the release's file it holds. Under the lock an action is written only from a file taken for
/// it as it now stands.
/// </summary>
public sealed record StagedFor(string TargetId, string OutputId, PipelineSlotRole Role, PublishActionKind Kind, string Sha256);

/// <summary>What is asked of a publication, beside the release and the facts.</summary>
/// <param name="Targets">The targets named; null for every target of the release.</param>
/// <param name="Rollback">The publisher says the release may be older than what a target has.</param>
/// <param name="Acknowledged">The powers the publisher agreed to.</param>
/// <param name="CaveRecord">Per target, which figures of its cave's record it writes; a target not named writes none.</param>
/// <param name="Staged">
/// Null for a plan that is advice — the preview, the request, the job's first look. Under the lock,
/// the files taken for this publication: an action that needs a file not taken for it, or a power
/// that was not agreed to, is then withheld as changed meanwhile instead of being asked.
/// </param>
public sealed record PublishAsk(
    IReadOnlyList<string>? Targets,
    bool Rollback,
    IReadOnlySet<string> Acknowledged,
    IReadOnlyDictionary<string, CaveRecordAsk>? CaveRecord = null,
    IReadOnlySet<StagedFor>? Staged = null)
{
    /// <summary>Whether this is the plan that is applied, made under the lock.</summary>
    public bool UnderLock => Staged is not null;
}

/// <summary>
/// What a publication of a release would do, decided from the facts alone: the one function the
/// preview, the request, the job and automatic publishing ask, so what a person is shown is what
/// is done.
/// </summary>
/// <remarks>
/// <para>
/// Pure: no clock, no store, and the same answer for the same facts in whatever order they are
/// given. The actions follow the release's targets and the manifest's outputs.
/// </para>
/// <para>
/// "Unchanged" is judged against the file the slot's thing holds now, never against what the
/// pipeline last wrote there: somebody may have replaced a revision, a model's file or a sheet's
/// source by hand since, and publishing again is how that is put back.
/// </para>
/// <para>
/// Nothing is dropped. An output that cannot be written is withheld with its code and stays among
/// the actions; only an output published as a download is not an action, and is recorded as one
/// by the result.
/// </para>
/// </remarks>
public static class PublishPlanner
{
    /// <summary>The roles a manifest's output is written through, in order: a plan laid on the map is a document and a sheet.</summary>
    public static IReadOnlyList<PipelineSlotRole> RolesOf(OutputPublish publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return publish.To switch
        {
            "model" or "survey-model" => [PipelineSlotRole.Model],
            "document" => publish.Placement is null
                ? [PipelineSlotRole.Document]
                : [PipelineSlotRole.Document, PipelineSlotRole.MapSheet],
            "map-sheet" => [PipelineSlotRole.MapSheet],
            "vector-layer" => [PipelineSlotRole.VectorLayer],
            _ => [],
        };
    }

    /// <summary>The targets a release was built for: those of its outputs, its figures and what it missed, in that order.</summary>
    public static IReadOnlyList<string> TargetsOf(ReleaseManifest release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return release.Targets.Count > 0
            ? release.Targets
            : [.. release.Outputs.Select(o => o.TargetId)
                .Concat(release.Figures.Keys.Order(StringComparer.Ordinal))
                .Concat(release.Missing.Select(m => m.TargetId))
                .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The targets a publication of <paramref name="release"/> covers: those named, or every one.</summary>
    public static IReadOnlyList<string> CoveredTargets(ReleaseManifest release, IReadOnlyList<string>? named) =>
        named is null ? TargetsOf(release) : [.. named.Distinct(StringComparer.Ordinal)];

    public static PublishPlan Plan(ReleaseManifest release, PublishFacts facts, PublishAsk ask)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(ask);

        var releaseTargets = TargetsOf(release);
        var covered = CoveredTargets(release, ask.Targets);
        if (covered.Any(t => !releaseTargets.Contains(t, StringComparer.Ordinal)))
        {
            return PublishPlan.Refused(PublishCodes.TargetUnknown);
        }

        // Covered targets in the release's own order, so the plan does not depend on how they were named.
        var targets = releaseTargets.Where(t => covered.Contains(t, StringComparer.Ordinal))
            .Select(t => facts.Targets.FirstOrDefault(f => f.TargetId == t) ?? Unbound(t))
            .ToList();

        // Judged per target: rolling one target back while another moves forward is two different acts.
        if (!ask.Rollback && targets.Any(t => t.LiveReleaseNumber is { } live && live > release.Number))
        {
            return PublishPlan.Refused(PublishCodes.OlderThanLive);
        }

        if (targets.Any(t => t.CaveId is not null && !t.PublisherWritesCave))
        {
            return PublishPlan.Refused(PublishCodes.CaveWriteRequired);
        }

        // A release of sources alone has no target to ask about, and still writes a cave: its
        // sources are filed as a version of the link's own.
        if (release.ArchiveOnly && targets.Count == 0 && !facts.ArchiveCaveWritable)
        {
            return PublishPlan.Refused(PublishCodes.CaveWriteRequired);
        }

        if (CurrentAskedTwice(release, targets))
        {
            return PublishPlan.Refused(PublishCodes.CurrentTwice);
        }

        var asks = ask.CaveRecord ?? new Dictionary<string, CaveRecordAsk>();
        if (RecordAskedTwice(targets, asks))
        {
            return PublishPlan.Refused(PublishCodes.CaveRecordTwice);
        }

        var actions = new List<PublishAction>();
        var powers = new List<PowerAsked>();
        foreach (var target in targets)
        {
            foreach (var output in release.Outputs.Where(o => o.TargetId == target.TargetId))
            {
                foreach (var role in RolesOf(output.Publish))
                {
                    var slot = facts.Slots.FirstOrDefault(s =>
                        s.TargetId == target.TargetId && s.OutputId == output.OutputId && s.Role == role);
                    var action = Decide(output, role, target, slot, facts);
                    (action, var power) = Powers(action, output, target, facts.Settings);
                    if (ask.UnderLock)
                    {
                        action = UnderLock(action, power, ask);
                        power = action.Kind == PublishActionKind.Withheld ? null : power;
                    }

                    actions.Add(action);
                    if (power is not null)
                    {
                        powers.Add(power);
                    }
                }
            }

            // An output the build did not make keeps what its slot holds, said once per slot.
            foreach (var missing in release.Missing.Where(m => m.TargetId == target.TargetId))
            {
                foreach (var slot in facts.Slots.Where(s => s.TargetId == target.TargetId && s.OutputId == missing.OutputId)
                    .OrderBy(s => s.Role))
                {
                    actions.Add(new PublishAction(
                        target.TargetId, target.CaveId, missing.OutputId, slot.Role, PublishActionKind.Withheld,
                        PublishCodes.OutputMissing, SlotId: slot.SlotId));
                }
            }
        }

        var record = new List<CaveRecordChange>();
        foreach (var target in targets.Where(t => t.CaveId is not null))
        {
            var wants = asks.TryGetValue(target.TargetId, out var a) ? a : CaveRecordAsk.Keep;
            release.Figures.TryGetValue(target.TargetId, out var figures);
            if (wants.Length && Change(target, CaveRecordField.Length, figures?.LengthM, target.SurveyedLengthM, target.LengthWrittenBy) is { } length)
            {
                record.Add(length);
            }

            if (wants.Depth && Change(target, CaveRecordField.Depth, figures?.DepthM, target.DepthM, target.DepthWrittenBy) is { } depth)
            {
                record.Add(depth);
            }
        }

        for (var i = 0; i < record.Count; i++)
        {
            var change = record[i];
            if (change.WithheldCode is not null)
            {
                continue;
            }

            var power = new PowerAsked(
                PublishPowers.CaveRecord,
                change.WrittenBy,
                change.WrittenBy.Kind is Holder.Nobody or Holder.ThisLink,
                change.TargetId);
            if (ask.UnderLock && !ask.Acknowledged.Contains(PublishPowers.CaveRecord))
            {
                record[i] = change with { WithheldCode = PublishCodes.ChangedMeanwhile };
                continue;
            }

            powers.Add(power);
        }

        return new PublishPlan(null, actions, record, powers);
    }

    /// <summary>The names of the powers a plan asks, once each.</summary>
    public static IReadOnlySet<string> PowerNames(PublishPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.PowersAsked.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The powers a plan asks that <paramref name="acknowledged"/> does not name, in a stable order.</summary>
    public static IReadOnlyList<string> NotAcknowledged(PublishPlan plan, IReadOnlySet<string> acknowledged)
    {
        ArgumentNullException.ThrowIfNull(acknowledged);
        return [.. PowerNames(plan).Where(p => !acknowledged.Contains(p)).Order(StringComparer.Ordinal)];
    }

    /// <summary>The model kind an output's file is, by its ending; null for a file that is not a model.</summary>
    public static SurveyModelKind? ModelKindOf(ManifestOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var path = output.Path.ToLowerInvariant();
        return path.EndsWith(".lox", StringComparison.Ordinal) || path.EndsWith(".3d", StringComparison.Ordinal)
            ? SurveyModelKinds.Of(path.EndsWith(".lox", StringComparison.Ordinal) ? SurveyModelFormat.Lox : SurveyModelFormat.Survex3d)
            : null;
    }

    /// <summary>The kind of layer an output's file is read as, by its ending: a KML, or a shapefile in its archive; null for neither.</summary>
    public static GeofileFormat? LayerFormatOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".kml" => GeofileFormat.Kml,
            ".zip" => GeofileFormat.Shapefile,
            _ => null,
        };
    }

    private static TargetFacts Unbound(string targetId) => new(
        targetId, null, false, false, false, null, null, HeldBy.Nobody, null, HeldBy.Nobody,
        new Dictionary<SurveyModelKind, HeldBy>());

    private static PublishAction Decide(ManifestOutput output, PipelineSlotRole role, TargetFacts target, SlotFacts? slot, PublishFacts facts)
    {
        PublishAction Withheld(string code) =>
            new(target.TargetId, target.CaveId, output.OutputId, role, PublishActionKind.Withheld, code, SlotId: slot?.SlotId, Sha256: output.Sha256);

        if (target.CaveId is null)
        {
            return Withheld(PublishCodes.TargetUnbound);
        }

        // A slot belongs to the cave its thing was made in. A target bound to another cave since
        // would have this output written into a thing of the old cave, under the new one's rights.
        // Binding a target retires its slots, so no live slot should differ from its target's cave;
        // this is the check that holds should any other path change a target's cave without that.
        if (slot?.CaveId is { } slotCave && slotCave != target.CaveId)
        {
            return Withheld(PublishCodes.SlotOfAnotherCave);
        }

        // A layer's features are coordinates, and a target's configuration may draw every cave the
        // repository covers into its file. Asked in the order the layer writer asks it, with its codes.
        if (role == PipelineSlotRole.VectorLayer && !PublishSettings.VectorLayersOfProtectedCaves)
        {
            var protectedCovered = facts.ProtectedCoveredCaves ?? [];
            if (target.Protected || protectedCovered.Contains(target.CaveId.Value))
            {
                return Withheld(PublishCodes.CaveProtected);
            }

            if (protectedCovered.Any(c => c != target.CaveId))
            {
                return Withheld(PublishCodes.CoveredCaveProtected);
            }
        }

        var placedByBox = role == PipelineSlotRole.MapSheet && output.Publish.Placement == "bbox";
        if ((role == PipelineSlotRole.VectorLayer || placedByBox) && !target.Georeferenced)
        {
            return Withheld(PublishCodes.NotGeoreferenced);
        }

        if (role == PipelineSlotRole.VectorLayer)
        {
            if (facts.LayerFileProblems?.GetValueOrDefault(output.Sha256) is { } problem)
            {
                return Withheld(problem);
            }

            // A layer keeps its style and its place in saved views, which were made for one kind of file.
            if (slot is { EntityThere: true, LayerFormat: { } holds } && LayerFormatOf(output.Path) != holds)
            {
                return Withheld(PublishCodes.LayerFormatChanged);
            }
        }

        if (slot is { EntityThere: true } there)
        {
            if (there.Busy)
            {
                return Withheld(PublishCodes.EntityBusy);
            }

            if (there.CurrentSha256 == output.Sha256)
            {
                return new PublishAction(
                    target.TargetId, target.CaveId, output.OutputId, role, PublishActionKind.Unchanged, SlotId: there.SlotId, Sha256: output.Sha256);
            }

            // A model that is placed would be replaced by one that cannot be: the cave's current
            // model would be the one that fails to read.
            if (role == PipelineSlotRole.Model && there.HasCoordinateSystem == true && !target.Georeferenced)
            {
                return Withheld(PublishCodes.NotGeoreferenced);
            }

            return new PublishAction(
                target.TargetId,
                target.CaveId,
                output.OutputId,
                role,
                PublishActionKind.Update,
                ChangedByHand: there.LastSha256 is not null && there.CurrentSha256 != there.LastSha256,
                SlotId: there.SlotId,
                Sha256: output.Sha256);
        }

        var powers = target.Powers ?? facts.Powers;
        var mayCreate = role switch
        {
            PipelineSlotRole.Document => powers.MayCreateDocument,
            PipelineSlotRole.MapSheet => powers.MayCreateMapSheet,
            PipelineSlotRole.VectorLayer => powers.MayCreateVectorLayer,
            _ => true,
        };
        return mayCreate
            ? new PublishAction(target.TargetId, target.CaveId, output.OutputId, role, PublishActionKind.Create, SlotId: slot?.SlotId, Sha256: output.Sha256)
            : Withheld(PublishCodes.CreateForbidden);
    }

    /// <summary>The power an action asks, if any, with whether a standing acknowledgement may give it.</summary>
    private static (PublishAction Action, PowerAsked? Power) Powers(
        PublishAction action, ManifestOutput output, TargetFacts target, PublishSettings settings)
    {
        if (action.Kind is not (PublishActionKind.Create or PublishActionKind.Update))
        {
            return (action, null);
        }

        // Nothing new is created in somebody's name by automatic publishing after its first publication.
        var createAllowed = action.Kind != PublishActionKind.Create || !settings.PublishedAutomaticallySinceSwitch;
        switch (action.Role)
        {
            case PipelineSlotRole.Model when output.Publish.Current && ModelKindOf(output) is { } kind:
                // Nothing moves only when this very slot's model holds the mark. Another model of this
                // link holding it is a move all the same, asked like any other — and, being the link's
                // own, one a standing agreement may give as it may take a mark nobody holds.
                var holder = target.CurrentMarks.TryGetValue(kind, out var held) ? held : HeldBy.Nobody;
                return holder.Kind == Holder.ThisLink && action.Kind == PublishActionKind.Update && holder.SlotId == action.SlotId
                    ? (action, null)
                    : (action, new PowerAsked(
                        PublishPowers.CurrentModel, holder, (holder.Kind is Holder.Nobody or Holder.ThisLink) && createAllowed, action.TargetId));
            case PipelineSlotRole.MapSheet when action.Kind == PublishActionKind.Create:
                return (action, new PowerAsked(PublishPowers.NewMapSheet, HeldBy.Nobody, createAllowed, action.TargetId));
            case PipelineSlotRole.VectorLayer when action.Kind == PublishActionKind.Create:
                return (action, new PowerAsked(PublishPowers.NewVectorLayer, HeldBy.Nobody, createAllowed, action.TargetId));
            default:
                return (action, null);
        }
    }

    /// <summary>
    /// The plan that is applied: an action whose file was not taken for it as it now stands, or that
    /// needs a power nobody agreed to, is withheld as changed meanwhile — never an error.
    /// </summary>
    private static PublishAction UnderLock(PublishAction action, PowerAsked? power, PublishAsk ask)
    {
        if (action.Kind is not (PublishActionKind.Create or PublishActionKind.Update))
        {
            return action;
        }

        var staged = action.Sha256 is { } sha
            && ask.Staged!.Contains(new StagedFor(action.TargetId, action.OutputId, action.Role, action.Kind, sha));
        var agreed = power is null || ask.Acknowledged.Contains(power.Name);
        return staged && agreed
            ? action
            : action with { Kind = PublishActionKind.Withheld, Code = PublishCodes.ChangedMeanwhile, ChangedByHand = false };
    }

    private static CaveRecordChange? Change(TargetFacts target, CaveRecordField field, double? figure, double? record, HeldBy writtenBy)
    {
        if (CaveRecordFigures.Rounded(figure) is not { } rounded)
        {
            return new CaveRecordChange(target.TargetId, target.CaveId!.Value, field, record, null, null, writtenBy, PublishCodes.FigureMissing);
        }

        // The record holds metres to two places, rounded as its writer rounds them; a figure that
        // rounds to what it holds changes nothing.
        var declared = CaveRecordFigures.Rounded(record);
        if (declared == rounded)
        {
            return null;
        }

        var agreement = field == CaveRecordField.Length
            ? CaveSurveyIndices.CompareLength((double)rounded, declared).Agreement
            : CaveSurveyIndices.CompareDepth((double)rounded, declared).Agreement;
        return new CaveRecordChange(target.TargetId, target.CaveId!.Value, field, record, (double)rounded, agreement, writtenBy);
    }

    private static bool CurrentAskedTwice(ReleaseManifest release, IReadOnlyList<TargetFacts> targets)
    {
        var asked = new HashSet<(Guid Cave, SurveyModelKind Kind)>();
        foreach (var target in targets.Where(t => t.CaveId is not null))
        {
            foreach (var output in release.Outputs.Where(o =>
                o.TargetId == target.TargetId && o.Publish.Current && RolesOf(o.Publish).Contains(PipelineSlotRole.Model)))
            {
                if (ModelKindOf(output) is { } kind && !asked.Add((target.CaveId!.Value, kind)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool RecordAskedTwice(IReadOnlyList<TargetFacts> targets, IReadOnlyDictionary<string, CaveRecordAsk> asks)
    {
        var asked = new HashSet<(Guid Cave, CaveRecordField Field)>();
        foreach (var target in targets.Where(t => t.CaveId is not null))
        {
            if (!asks.TryGetValue(target.TargetId, out var wants))
            {
                continue;
            }

            if ((wants.Length && !asked.Add((target.CaveId!.Value, CaveRecordField.Length)))
                || (wants.Depth && !asked.Add((target.CaveId!.Value, CaveRecordField.Depth))))
            {
                return true;
            }
        }

        return false;
    }
}
