// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes one kind of thing of a cave from a release's output: a survey model, a document, a map
/// sheet, a vector layer. Registered once per role; a publication asks for the writer of an
/// action's role and nothing else.
/// </summary>
/// <remarks>
/// The facts come from the writers because only the code that owns a kind of thing knows where the
/// hash of the file it holds now is — a document's head revision, a model's file, a sheet's source,
/// a layer's file.
/// </remarks>
public interface ISlotWriter
{
    PipelineSlotRole Role { get; }

    /// <summary>
    /// What a plan needs to know of a slot's thing: there or gone (in the bin counts as gone), busy,
    /// the hash of the file it holds now. With <paramref name="forUpdate"/>, also locks the thing for
    /// the rest of the caller's transaction.
    /// </summary>
    Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct);

    /// <summary>
    /// Writes one output into its thing, inside the publication's transaction and under a savepoint
    /// of its own. A state the planner has a code for is thrown as <see cref="SlotRefused"/>, never
    /// as another exception: the caller rolls back to the savepoint and withholds the output.
    /// </summary>
    Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct);

    /// <summary>
    /// Inside the publication's transaction, for every live slot of a published target whatever was
    /// done to it: what must hold of the thing however it was left — a protected cave's document
    /// narrowed and detached, a sheet's or a layer's tie to its cave set again, a model's version.
    /// <paramref name="coveredCaves"/> are the caves the release and the publication cover.
    /// </summary>
    Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, IReadOnlyCollection<Guid> coveredCaves, SurveyUpload? version, AccessContext publisher, CancellationToken ct);
}

/// <summary>One output to write into its thing.</summary>
/// <param name="Publication">The publication being applied.</param>
/// <param name="Release">The release it publishes.</param>
/// <param name="Output">The output, as the manifest records it.</param>
/// <param name="Files">The output's files, already taken into the file store.</param>
/// <param name="Slot">The slot to write; null when the action creates one.</param>
/// <param name="Cave">The cave the target feeds.</param>
/// <param name="Survey">The cave's survey for the link.</param>
/// <param name="Version">The survey version the publication made for the cave.</param>
/// <param name="Publisher">Whose publication it is.</param>
/// <param name="Kind">Create or update.</param>
public sealed record SlotWrite(
    PipelinePublication Publication,
    PipelineRelease Release,
    PipelineReleaseOutput Output,
    IReadOnlyList<StoredContent> Files,
    PipelineSlot? Slot,
    Feature Cave,
    CaveSurvey Survey,
    SurveyUpload Version,
    AccessContext Publisher,
    PublishActionKind Kind);

/// <summary>What a write made: the thing, the stored file it now holds, and what else was done to it.</summary>
public sealed record SlotWritten(Guid EntityId, Guid? StoredFileId, SlotNotes Notes);

/// <summary>
/// A writer's refusal of a state the planner knows — the thing busy, changed or gone since the plan.
/// The publication withholds the output with <see cref="Code"/> and goes on; any other exception
/// fails the publication.
/// </summary>
public sealed class SlotRefused(string code, string? message = null)
    : Exception(message ?? $"The slot's thing refused the write: {code}.")
{
    /// <summary>One of the withheld codes of <see cref="PublishCodes"/>.</summary>
    public string Code { get; } = code;
}
