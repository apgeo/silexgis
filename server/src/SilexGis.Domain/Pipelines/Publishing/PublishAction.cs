// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>What a publication does with one output of one target.</summary>
public enum PublishActionKind
{
    /// <summary>Nothing holds it yet, or what held it is gone: a new thing of the cave is made.</summary>
    Create = 0,

    /// <summary>The slot's thing is there and holds another file: it is given the release's.</summary>
    Update = 1,

    /// <summary>The slot's thing already holds a file with the release's hash: nothing is copied.</summary>
    Unchanged = 2,

    /// <summary>Not done, for the reason its code gives; what the slot holds stays.</summary>
    Withheld = 3,
}

/// <summary>
/// One output of one target, as a publication would treat it. <paramref name="Code"/> is set exactly
/// when <paramref name="Kind"/> is <see cref="PublishActionKind.Withheld"/>.
/// </summary>
/// <param name="TargetId">The target the output belongs to.</param>
/// <param name="CaveId">The cave the target feeds; null when its bound cave is gone or in the bin.</param>
/// <param name="OutputId">The output's id in the release's manifest.</param>
/// <param name="Role">What kind of thing of the cave it is written into.</param>
/// <param name="Kind">What is done.</param>
/// <param name="Code">The stable code of a withheld action.</param>
/// <param name="ChangedByHand">
/// For an update: what the thing holds is not what the pipeline last wrote there, so somebody changed
/// it since, and the publication replaces that change.
/// </param>
/// <param name="SlotId">The slot written, or null when there is none yet.</param>
/// <param name="Sha256">The release's file for the output; null when the release lacks it.</param>
public sealed record PublishAction(
    string TargetId,
    Guid? CaveId,
    string OutputId,
    PipelineSlotRole Role,
    PublishActionKind Kind,
    string? Code = null,
    bool ChangedByHand = false,
    Guid? SlotId = null,
    string? Sha256 = null);

/// <summary>Which figure of a cave's record a publication writes.</summary>
public enum CaveRecordField
{
    Length = 0,
    Depth = 1,
}

/// <summary>
/// One change a publication would make to a cave's record. <paramref name="WithheldCode"/> set means
/// the change is not made, for that reason.
/// </summary>
/// <param name="TargetId">The target whose figure it is.</param>
/// <param name="CaveId">The cave whose record it is.</param>
/// <param name="Field">The figure.</param>
/// <param name="Old">What the record holds now, in metres.</param>
/// <param name="New">What the release measured, in metres; null when its log gives none.</param>
/// <param name="Agreement">How far the two agree, as the cave page judges a record against a model.</param>
/// <param name="WrittenBy">Who wrote the value being replaced.</param>
/// <param name="WithheldCode">The stable code when the change is not made.</param>
public sealed record CaveRecordChange(
    string TargetId,
    Guid CaveId,
    CaveRecordField Field,
    double? Old,
    double? New,
    MorphometryAgreement? Agreement,
    HeldBy WrittenBy,
    string? WithheldCode = null);

/// <summary>Who holds a thing a publication would take: a cave's current mark, or a figure of its record.</summary>
public enum Holder
{
    /// <summary>Nobody: the mark is free, the field empty.</summary>
    Nobody = 0,

    /// <summary>The link that publishes, by its last publication.</summary>
    ThisLink = 1,

    /// <summary>A person, by hand.</summary>
    Person = 2,

    /// <summary>Another repository's publications.</summary>
    OtherRepository = 3,
}

/// <summary>
/// Who holds something, and — for another repository — its name, which is given only when the
/// publisher may see that link; otherwise it is "another repository" and nothing more. For a mark
/// this link holds, <paramref name="SlotId"/> is the slot whose thing holds it.
/// </summary>
public sealed record HeldBy(Holder Kind, string? RepositoryName = null, Guid? SlotId = null)
{
    public static HeldBy Nobody { get; } = new(Holder.Nobody);
}

/// <summary>
/// A power a publication needs the publisher to agree to. <paramref name="StandingMayGive"/> says
/// whether the acknowledgement automatic publishing holds may give it, or it must wait for a person.
/// </summary>
/// <param name="Name">One of <see cref="PublishPowers"/>.</param>
/// <param name="From">From whom it takes what it takes.</param>
/// <param name="StandingMayGive">Whether a standing acknowledgement may give it.</param>
/// <param name="TargetId">The target that asks it.</param>
public sealed record PowerAsked(string Name, HeldBy From, bool StandingMayGive, string? TargetId = null);

/// <summary>
/// What a publication would do: a refusal, or its actions, its changes to the caves' records and the
/// powers it needs agreed to. A plan whose every action is withheld or unchanged is still a plan.
/// </summary>
/// <param name="Refusal">The stable code when nothing may be published at all.</param>
/// <param name="Actions">Per target and output, what is done.</param>
/// <param name="CaveRecord">The changes to caves' records.</param>
/// <param name="PowersAsked">What the publisher must agree to.</param>
public sealed record PublishPlan(
    string? Refusal,
    IReadOnlyList<PublishAction> Actions,
    IReadOnlyList<CaveRecordChange> CaveRecord,
    IReadOnlyList<PowerAsked> PowersAsked)
{
    public static PublishPlan Refused(string code) => new(code, [], [], []);
}

/// <summary>The powers a publication may ask, by the names a request acknowledges them with.</summary>
public static class PublishPowers
{
    /// <summary>Moving a cave's current mark onto a model that does not hold it.</summary>
    public const string CurrentModel = "current-model";

    /// <summary>Writing a figure of a cave's record.</summary>
    public const string CaveRecord = "cave-record";

    /// <summary>Adding a map sheet to the map.</summary>
    public const string NewMapSheet = "new-map-sheet";

    /// <summary>Adding a vector layer to the map.</summary>
    public const string NewVectorLayer = "new-vector-layer";

    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>([CurrentModel, CaveRecord, NewMapSheet, NewVectorLayer], StringComparer.Ordinal);
}
