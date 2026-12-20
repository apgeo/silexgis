// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// One action of the plan that was applied, with what its writer made: the thing, the stored file
/// it now holds, what else was done to it, and the slot it was written through.
/// </summary>
/// <param name="Action">The action as it ended: a write the writer refused is withheld with its code.</param>
/// <param name="EntityId">The thing written or left; null for a withheld action with no thing.</param>
/// <param name="StoredFileId">The stored file the thing now holds, for a written action.</param>
/// <param name="Notes">What tending the slot did.</param>
public sealed record AppliedAction(PublishAction Action, Guid? EntityId = null, Guid? StoredFileId = null, SlotNotes? Notes = null);

/// <summary>What one output became, as a publication's page shows it.</summary>
/// <param name="Target">The target.</param>
/// <param name="Output">The output.</param>
/// <param name="Role"><c>model</c>, <c>document</c>, <c>map-sheet</c>, <c>vector-layer</c> or <c>download</c>.</param>
/// <param name="Outcome"><c>created</c>, <c>updated</c>, <c>unchanged</c>, <c>withheld</c> or <c>download</c>.</param>
/// <param name="Code">The stable code of a withheld outcome.</param>
/// <param name="ChangedByHand">The thing held something else than the pipeline last wrote, and was written over.</param>
/// <param name="EntityKind">The kind of thing written: <c>survey-model</c>, <c>document</c>, <c>map-sheet</c> or <c>vector-layer</c>.</param>
/// <param name="EntityId">The thing.</param>
/// <param name="StoredFileId">The stored file it now holds.</param>
/// <param name="Notes">What tending it did.</param>
/// <param name="StationLinksLost">Written once the model has been read: links to stations it no longer has.</param>
/// <param name="ReadingFailed">Written once the model has been read: it could not be.</param>
public sealed record PublicationResultAction(
    string Target,
    string Output,
    string Role,
    string Outcome,
    string? Code = null,
    bool ChangedByHand = false,
    string? EntityKind = null,
    Guid? EntityId = null,
    Guid? StoredFileId = null,
    SlotNotes? Notes = null,
    int? StationLinksLost = null,
    bool? ReadingFailed = null);

/// <summary>One change of a cave's record, as a publication's page shows it.</summary>
/// <param name="Target">The target whose figure it is.</param>
/// <param name="Cave">The cave.</param>
/// <param name="Field"><c>length</c> or <c>depth</c>.</param>
/// <param name="Old">What the record held.</param>
/// <param name="New">What the release measured.</param>
/// <param name="Agreement">How the two compare, as the cave page judges them.</param>
/// <param name="Code">The stable code when the change was not made.</param>
/// <param name="LastWrittenBy"><c>nobody</c>, <c>this</c>, <c>person</c> or <c>repository</c>: who wrote the value replaced.</param>
public sealed record PublicationResultRecord(
    string Target,
    Guid Cave,
    string Field,
    double? Old,
    double? New,
    string? Agreement,
    string? Code,
    string LastWrittenBy);

/// <summary>
/// What a publication did, kept on its row as the page shows it, and written by the same function
/// that writes its output rows — so the rows that "latest" and Live per target are read from and
/// the result a person reads cannot say different things.
/// </summary>
/// <remarks>
/// It holds ids, outcomes and codes: no title, no coordinate, no figure the release does not
/// hold, and no storage path. Another repository is named by kind only, because whoever reads
/// this publication may not be allowed to see that repository.
/// </remarks>
public sealed record PublicationResult(
    IReadOnlyList<PublicationResultAction> Actions,
    IReadOnlyList<PublicationResultRecord> CaveRecord)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static PublicationResult Empty { get; } = new([], []);

    /// <summary>
    /// The result and the output rows of a publication of <paramref name="release"/> covering
    /// <paramref name="targets"/>, from the actions as they were applied and the record's changes
    /// as they were written. An output published as a download only is a row and an action of its own.
    /// </summary>
    public static (PublicationResult Result, IReadOnlyList<PipelinePublicationOutput> Rows) Build(
        Guid publicationId,
        ReleaseManifest release,
        IReadOnlyList<string> targets,
        IReadOnlyList<AppliedAction> applied,
        IReadOnlyList<CaveRecordChange> record)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(applied);
        ArgumentNullException.ThrowIfNull(record);

        var actions = new List<PublicationResultAction>();
        var rows = new List<PipelinePublicationOutput>();
        foreach (var done in applied)
        {
            var action = done.Action;
            var outcome = OutcomeOf(action.Kind);
            var written = action.Kind is PublishActionKind.Create or PublishActionKind.Update;
            actions.Add(new PublicationResultAction(
                action.TargetId,
                action.OutputId,
                RoleName(action.Role),
                OutcomeName(outcome),
                action.Code,
                action.ChangedByHand,
                done.EntityId is null ? null : EntityKindOf(action.Role),
                done.EntityId,
                written ? done.StoredFileId : null,
                done.Notes));
            rows.Add(new PipelinePublicationOutput
            {
                PipelinePublicationId = publicationId,
                TargetId = action.TargetId,
                OutputId = action.OutputId,
                Role = action.Role,
                Outcome = outcome,
                Code = action.Code,
                Sha256 = action.Sha256,
                PipelineSlotId = action.SlotId,
            });
        }

        foreach (var output in release.Outputs.Where(o =>
            targets.Contains(o.TargetId, StringComparer.Ordinal) && PublishPlanner.RolesOf(o.Publish).Count == 0))
        {
            actions.Add(new PublicationResultAction(
                output.TargetId, output.OutputId, RoleName(PipelineSlotRole.Download), OutcomeName(PipelinePublishOutcome.Download)));
            rows.Add(new PipelinePublicationOutput
            {
                PipelinePublicationId = publicationId,
                TargetId = output.TargetId,
                OutputId = output.OutputId,
                Role = PipelineSlotRole.Download,
                Outcome = PipelinePublishOutcome.Download,
                Sha256 = output.Sha256,
            });
        }

        var changes = record.Select(c => new PublicationResultRecord(
            c.TargetId,
            c.CaveId,
            c.Field == CaveRecordField.Length ? "length" : "depth",
            c.Old,
            c.New,
            c.Agreement is { } agreement ? JsonNamingPolicy.CamelCase.ConvertName(agreement.ToString()) : null,
            c.WithheldCode,
            HolderName(c.WrittenBy.Kind))).ToList();
        return (new PublicationResult(actions, changes), rows);
    }

    /// <summary>Whether the publication wrote anything to a cave: an output created or updated, or a figure of a record changed.</summary>
    public bool Wrote =>
        Actions.Any(a => a.Outcome is "created" or "updated") || CaveRecord.Any(c => c.Code is null);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The result stored on a row; empty for the <c>{}</c> of a publication still applying.</summary>
    public static PublicationResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        var parsed = JsonSerializer.Deserialize<PublicationResult>(json, Json);
        return parsed is null ? Empty : new PublicationResult(parsed.Actions ?? [], parsed.CaveRecord ?? []);
    }

    public static PipelinePublishOutcome OutcomeOf(PublishActionKind kind) => kind switch
    {
        PublishActionKind.Create => PipelinePublishOutcome.Created,
        PublishActionKind.Update => PipelinePublishOutcome.Updated,
        PublishActionKind.Unchanged => PipelinePublishOutcome.Unchanged,
        _ => PipelinePublishOutcome.Withheld,
    };

    public static string OutcomeName(PipelinePublishOutcome outcome) => outcome switch
    {
        PipelinePublishOutcome.Created => "created",
        PipelinePublishOutcome.Updated => "updated",
        PipelinePublishOutcome.Unchanged => "unchanged",
        PipelinePublishOutcome.Withheld => "withheld",
        _ => "download",
    };

    public static string RoleName(PipelineSlotRole role) => role switch
    {
        PipelineSlotRole.Model => "model",
        PipelineSlotRole.Document => "document",
        PipelineSlotRole.MapSheet => "map-sheet",
        PipelineSlotRole.VectorLayer => "vector-layer",
        _ => "download",
    };

    public static string EntityKindOf(PipelineSlotRole role) => role switch
    {
        PipelineSlotRole.Model => "survey-model",
        PipelineSlotRole.Document => "document",
        PipelineSlotRole.MapSheet => "map-sheet",
        _ => "vector-layer",
    };

    public static string HolderName(Holder holder) => holder switch
    {
        Holder.ThisLink => "this",
        Holder.Person => "person",
        Holder.OtherRepository => "repository",
        _ => "nobody",
    };
}
