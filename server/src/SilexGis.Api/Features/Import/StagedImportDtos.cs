// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Import;
using SilexGis.Infrastructure.Import;

namespace SilexGis.Api.Features.Import;

/// <summary>The nearest thing already in the registry, among what this caller may locate.</summary>
public sealed record ImportDuplicateDto(
    Guid FeatureId,
    string? Name,
    FeatureKind Kind,
    double DistanceMeters,
    double NameSimilarity,
    Guid? CaveFeatureId,
    string? CaveName);

/// <summary>
/// One row of the review table.
///
/// <para>
/// <c>geom</c> is the candidate's own point, and null for a track or an area: those are drawn
/// by the file's own map layer, which already exists, and a page of tracks would otherwise send
/// tens of thousands of vertices to draw a preview of a table.
/// </para>
/// </summary>
public sealed record ImportCandidateDto(
    long SourceId,
    CandidateGeometry Geometry,
    string? SourceName,
    string? SourceDescription,
    string? SourceCode,
    double? SourceElevation,
    string? RuleId,
    string? RuleName,
    IReadOnlyList<string> ConflictingRuleNames,
    ImportTargetKind? ProposedKind,
    string? ProposedCaveTypeCode,
    string? ProposedEntranceTypeCode,
    string? ProposedFeatureTypeCode,
    string? ProposedName,
    GeoJsonGeometry? Geom,
    ImportDuplicateDto? Duplicate,
    ImportDecision? Decision);

/// <summary>How many candidates one rule claimed — the dry run, rule by rule.</summary>
public sealed record RuleHitDto(string RuleId, string RuleName, int Count);

/// <summary>
/// What the file amounts to under a rule set, before anything is created.
///
/// <para>
/// <c>filteredSourceIds</c> is every row matching the current filter. <c>selectableSourceIds</c>
/// is the subset something says what to become — a proposal from a rule, or a decision the
/// reviewer has already made — and it is what "select all" selects. The two are separate
/// because they disagree: a row nobody has said anything about cannot be created, and a bulk
/// selector that took it anyway would produce a failure line per row at confirmation. The
/// server answers this rather than the browser, because a decision made on page one has to
/// count for a row on page nine.
/// </para>
/// <para>
/// <c>truncated</c> says the file is larger than one review reads, and the two row counts say
/// by how much; a silently shortened candidate list reads exactly like a complete one.
/// </para>
/// </summary>
public sealed record ImportPreviewDto(
    IReadOnlyList<ImportCandidateDto> Items,
    int Page,
    int PageSize,
    int TotalItems,
    IReadOnlyList<long> FilteredSourceIds,
    IReadOnlyList<long> SelectableSourceIds,
    int CandidateCount,
    int MatchedCount,
    int UnmatchedCount,
    int TrackCount,
    int AreaCount,
    bool Truncated,
    int FileRowCount,
    int ScannedRowCount,
    IReadOnlyList<RuleHitDto> RuleHits,
    TermRuleSetDto? RuleSet,
    /// <summary>
    /// The mapping step of a geology import: each distinct value of the outlines' lithology
    /// column, how many outlines carry it, the class it becomes and how (the reviewer's mapping,
    /// recognised on its own, or unmatched — created unclassified). Unmatched values first.
    /// Empty when the file's outlines carry no such column.
    /// </summary>
    IReadOnlyList<ImportLithologyValueDto> LithologyValues);

/// <summary>One distinct value of the outlines' lithology column, and the class it becomes.</summary>
public sealed record ImportLithologyValueDto(string Value, int Count, string? Code, LithologyMatchKind Match);

/// <summary>
/// Runs a rule set over a loaded file. A computation over a body, so a POST.
/// <c>rule</c> filters to what one rule claimed, or to <c>none</c> for the rows no rule did;
/// <c>hasDuplicate</c> filters to candidates with, or without, something already nearby.
/// </summary>
public sealed record ImportPreviewRequest(
    ImportOptions Options,
    int? Page,
    int? PageSize,
    string? Rule,
    ImportTargetKind? Kind,
    CandidateGeometry? Geometry,
    string? Search,
    bool? HasDuplicate);

/// <summary>
/// A review in progress, and what the installation lets this caller do with it —
/// <c>allowCreateWithoutReview</c> is the installation's setting, not a permission.
/// </summary>
public sealed record ImportSessionDto(
    Guid GeofileId,
    ImportOptions Options,
    IReadOnlyDictionary<string, ImportDecision> Decisions,
    bool AllowCreateWithoutReview,
    DateTimeOffset? UpdatedAt);

/// <summary>Saves the review. Sent as the reviewer works, so a closed tab costs nothing.</summary>
public sealed record ImportSessionWriteRequest(
    ImportOptions Options,
    IReadOnlyDictionary<string, ImportDecision> Decisions);

/// <summary>
/// Confirms a review: everything selected is created, as one revertible unit.
/// <c>withoutReview</c> creates everything the rules claimed instead of a selection — refused
/// unless the installation allows it, and the caller still needs the right to create features.
/// </summary>
public sealed record ImportCommitRequest(
    ImportOptions Options,
    IReadOnlyList<long> Selection,
    IReadOnlyDictionary<string, ImportDecision> Decisions,
    bool WithoutReview);

/// <summary>A candidate that could not be created, and why.</summary>
public sealed record ImportFailureDto(long SourceId, string? Name, string Code, string Reason);

/// <summary>What one confirmation did.</summary>
public sealed record ImportCommitResultDto(ImportBatchDto Batch, IReadOnlyList<ImportFailureDto> Failures);

/// <summary>One confirmation, as the history lists it.</summary>
public sealed record ImportBatchDto(
    Guid Id,
    ImportSource Source,
    Guid? GeofileId,
    string? GeofileName,
    Guid? TripLogId,
    Guid? TermRuleSetId,
    string? TermRuleSetName,
    Guid ConfirmedByUserId,
    ImportBatchMode Mode,
    int CreatedCount,
    int AttachedCount,
    int SkippedCount,
    DateTimeOffset ConfirmedAt,
    DateTimeOffset? RevertedAt,
    Guid? RevertedByUserId,
    bool CanRevert,
    /// <summary>
    /// Whether the batch waits for a reviewer (<c>pending</c>), was decided by one, or was never
    /// held (<c>notHeld</c>). A batch that waits has written nothing yet and cannot be undone.
    /// </summary>
    ImportReviewState ReviewState,
    /// <summary>When the batch was held for review; null for a batch that was not.</summary>
    DateTimeOffset? HeldAt,
    /// <summary>
    /// The rows that could not be created. Carried on the batch because the confirmation runs on
    /// the queue: by the time a row is refused there is no request left to tell, and the reviewer
    /// still has to be able to find out which of their rows did not land, and why.
    /// </summary>
    IReadOnlyList<ImportFailureDto> Failures);

/// <summary>One line of a batch: what a source row became, under which rule.</summary>
/// <remarks>
/// <para>
/// <c>TripTitle</c> is answered even where the trip itself is gone, out of what the line recorded
/// at the time. A trip survives an undo as a feature does — deleted, keeping its identifier, and
/// restorable — but once its restore window has run out it is removed outright and the line's
/// pointer at it goes null with it. Without a title kept here, an old reverted trip import would
/// render as a column of lines saying nothing at all, and "what did that import create" is
/// exactly the question somebody looking at a reverted batch is asking.
/// </para>
/// <para>
/// <c>TripDeleted</c> says the trip the line points at is deleted and can still be put back, the
/// way <c>FeatureDeleted</c> does for a feature. It is what lets a page send the reader to the
/// list of deleted trips rather than to an address that answers not found.
/// </para>
/// </remarks>
public sealed record ImportBatchItemDto(
    long Id,
    Guid? FeatureId,
    string? FeatureName,
    FeatureKind? FeatureKind,
    bool FeatureDeleted,
    Guid? AttachedToFeatureId,
    long? SourceFeatureId,
    string? RuleId,
    string? RuleName,
    ImportDecisionAction Action,
    Guid? TripLogId,
    string? TripTitle,
    bool TripDeleted,
    /// <summary>
    /// When an undo took this line back, wholly or in part. A phone upload can be undone a few
    /// lines at a time, so this is what says which of its lines are still in force.
    /// </summary>
    DateTimeOffset? UndoneAt,
    /// <summary>
    /// The name of the row an updating or deleting line changed (<c>AttachedToFeatureId</c>), read
    /// as <c>FeatureName</c> is: only what the caller may see. A phone upload's lines are mostly
    /// of this kind, and without a name each would read as a line that created nothing.
    /// </summary>
    string? AttachedToFeatureName,
    /// <summary>Whether that row is deleted now.</summary>
    bool AttachedToFeatureDeleted);

/// <summary>
/// Where an object came from: which file, which rule, who confirmed it, when. The source
/// properties are the row's own attributes verbatim — what makes a bad mapping recoverable
/// months later without the original file. They often hold the row's coordinates, so they are null
/// for a reader who may read the object and not place it exactly, and so is the number of the
/// source row (<c>Item.SourceFeatureId</c>), which leads to the same values.
/// </summary>
public sealed record ImportProvenanceDto(
    ImportBatchDto Batch,
    ImportBatchItemDto Item,
    System.Text.Json.JsonElement? SourceProperties);

public sealed class ImportPreviewRequestValidator : AbstractValidator<ImportPreviewRequest>
{
    public ImportPreviewRequestValidator()
    {
        RuleFor(x => x.Options).NotNull().SetValidator(new ImportOptionsValidator()!);
    }
}

/// <summary>How much one review may carry, and how each decision in it is held.</summary>
internal static class ImportReviewRules
{
    /// <summary>
    /// The most decisions, and the most candidates selected, one review may carry: a candidate per
    /// row of a file far larger than any cave registry. A review is stored and read back whole on
    /// every save, so without a bound one request could make every later save of it unbounded too.
    /// </summary>
    public const int MaxEntries = 200_000;

    public static void Apply<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, IEnumerable<KeyValuePair<string, ImportDecision>>?>> decisions)
    {
        validator.RuleFor(decisions)
            .Must(d => d is null || d.Count() <= MaxEntries)
            .WithMessage($"A review holds at most {MaxEntries} decisions.");
        // An enum binds any number of its underlying type; one outside the defined actions would be
        // stored in the review and read differently by the preview and by the confirmation.
        validator.RuleForEach(decisions).ChildRules(entry =>
        {
            entry.RuleFor(e => e.Key).MaximumLength(40);
            entry.RuleFor(e => e.Value.Action).IsInEnum().When(e => e.Value is not null);
            entry.RuleFor(e => e.Value.Kind).IsInEnum().When(e => e.Value is not null);
            entry.RuleFor(e => e.Value.Name).MaximumLength(255).When(e => e.Value is not null);
            entry.RuleFor(e => e.Value.FeatureTypeCode).MaximumLength(100).When(e => e.Value is not null);
            entry.RuleFor(e => e.Value.CaveTypeCode).MaximumLength(100).When(e => e.Value is not null);
            entry.RuleFor(e => e.Value.EntranceTypeCode).MaximumLength(100).When(e => e.Value is not null);
        });
    }
}

public sealed class ImportSessionWriteRequestValidator : AbstractValidator<ImportSessionWriteRequest>
{
    public ImportSessionWriteRequestValidator()
    {
        RuleFor(x => x.Options).NotNull().SetValidator(new ImportOptionsValidator()!);
        RuleFor(x => x.Decisions).NotNull();
        ImportReviewRules.Apply(this, x => x.Decisions);
    }
}

public sealed class ImportCommitRequestValidator : AbstractValidator<ImportCommitRequest>
{
    public ImportCommitRequestValidator()
    {
        RuleFor(x => x.Options).NotNull().SetValidator(new ImportOptionsValidator()!);
        RuleFor(x => x.Selection).NotNull();
        RuleFor(x => x.Selection)
            .Must(s => s is null || s.Count <= ImportReviewRules.MaxEntries)
            .WithMessage($"A confirmation selects at most {ImportReviewRules.MaxEntries} candidates.");
        ImportReviewRules.Apply(this, x => x.Decisions);

        // A reviewed confirmation of no rows would queue a job that records an empty batch.
        // Without review the selection is the rules' to make, so the caller sends none.
        RuleFor(x => x.Selection).NotEmpty().When(x => !x.WithoutReview);
    }
}

/// <summary>
/// Bounds on the whole-file choices. The duplicate radius has a ceiling because it decides how
/// wide a proximity read runs, and an unbounded one over a page of candidates spread across a
/// massif would sweep the installation.
/// </summary>
public sealed class ImportOptionsValidator : AbstractValidator<ImportOptions>
{
    public ImportOptionsValidator()
    {
        RuleFor(x => x.Elevation).IsInEnum();
        RuleFor(x => x.Tracks).IsInEnum();
        RuleFor(x => x.Visibility).IsInEnum();
        RuleFor(x => x.NamePrefix).MaximumLength(100);
        RuleFor(x => x.DuplicateRadiusMeters)
            .InclusiveBetween(0, ImportOptions.MaxDuplicateRadiusMeters);
        RuleFor(x => x.TrackFeatureTypeCode)
            .NotEmpty()
            .When(x => x.Tracks == ImportTrackHandling.ImportAsLine)
            .WithMessage("Say which kind of line feature a track becomes.");
        RuleFor(x => x.Areas).IsInEnum();
        RuleFor(x => x.AreaFeatureTypeCode)
            .NotEmpty()
            .When(x => x.Areas == ImportAreaHandling.ImportAsArea)
            .WithMessage("Say which kind of area an outline becomes.");
        // Both lists are stored with the session on every save and sent back on every commit, the
        // tags as one membership list, so neither may grow past what a person could have chosen.
        RuleFor(x => x.Languages).Cascade(CascadeMode.Stop).NotNull()
            .Must(languages => languages.Count <= MaxLanguages)
            .WithMessage($"At most {MaxLanguages} languages.");
        RuleForEach(x => x.Languages)
            .Must(language => !string.IsNullOrWhiteSpace(language) && language.Length <= MaxLanguageTagLength)
            .WithMessage($"A language is a non-empty tag of at most {MaxLanguageTagLength} characters.")
            .When(x => x.Languages is not null && x.Languages.Count <= MaxLanguages);
        RuleFor(x => x.TagIds).Cascade(CascadeMode.Stop).NotNull()
            .Must(ids => ids.Count <= MaxTags)
            .WithMessage($"At most {MaxTags} tags.");
        RuleFor(x => x.Mapping).NotNull();
        RuleFor(x => x.Mapping.LithologyField).MaximumLength(200).When(x => x.Mapping is not null);
        RuleFor(x => x.Mapping.LithologyValues)
            .NotNull()
            .Must(values => values.Count <= MaxLithologyValues)
            .WithMessage($"A lithology mapping answers at most {MaxLithologyValues} source values.")
            .When(x => x.Mapping is not null);

        // The vocabulary is closed: a mapping to any other code would store a class no statistic
        // can say is karstifiable or not, so it is refused here rather than quietly dropped.
        RuleForEach(x => x.Mapping.LithologyValues)
            .Must(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Key.Length <= 200)
            .WithMessage("A mapped source value must be a non-empty text of at most 200 characters.")
            .Must(pair => Lithology.Find(pair.Value) is not null)
            .WithMessage((_, pair) => $"'{pair.Value}' is not a lithology class.")
            .When(x => x.Mapping?.LithologyValues is not null);
    }

    /// <summary>More distinct rock names than any geology map's legend carries.</summary>
    public const int MaxLithologyValues = 500;

    /// <summary>More languages than any term rule set is written in.</summary>
    public const int MaxLanguages = 50;

    /// <summary>The longest language tag stored anywhere else in the application.</summary>
    public const int MaxLanguageTagLength = 32;

    /// <summary>The same tag ceiling the photograph import keeps.</summary>
    public const int MaxTags = 50;
}

/// <summary>
/// What a confirmation answers with now that the objects are created on the queue.
/// </summary>
/// <param name="JobId">The job to watch. Its completion is what says the batch is whole. None while the import waits for a reviewer.</param>
/// <param name="BatchId">
/// Where the objects will be. Decided before the work starts, so the reviewer can be taken to the
/// batch immediately rather than made to guess which one appeared most recently — and so a job
/// retried after its transaction committed can tell that it has already run.
/// </param>
/// <param name="Queued">How many rows were confirmed, so the page can say what it is waiting for.</param>
/// <param name="Held">
/// The account's imports wait for a reviewer: nothing is queued (no <paramref name="JobId"/>), the
/// batch waits with one line per row it would write, and a reviewer's acceptance creates them.
/// </param>
public sealed record ImportCommitAcceptedDto(long? JobId, Guid BatchId, int Queued, bool Held = false);
