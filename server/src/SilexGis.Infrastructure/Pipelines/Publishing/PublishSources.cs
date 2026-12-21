// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// What a release's survey version is filed with beside nothing it publishes — the commit's snapshot,
/// each compile's configuration and log — as the publication staged them into the file store before
/// the apply: found by artefact kind, target and hash.
/// </summary>
/// <remarks>
/// The version writer files these stored files under the version it makes instead of copying them
/// out of the build store itself, so that every file a publication puts in the file store is listed
/// on its row first, counted against the publisher's room with the rest, and copied before the
/// link's lock rather than under it. A file staged and never filed is deleted after the commit with
/// the publication's other unused files.
/// </remarks>
public sealed class PublishSources(IReadOnlyDictionary<(string Kind, string Target, string Sha256), StoredContent> files)
{
    /// <summary>No source staged: the writer files no snapshot, configuration or log.</summary>
    public static PublishSources None { get; } = new(new Dictionary<(string, string, string), StoredContent>());

    /// <summary>The staged file of an artefact, or null when none was staged for it.</summary>
    public StoredContent? Of(PipelineArtefact artefact)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        return files.GetValueOrDefault((artefact.Kind, artefact.TargetId ?? "", artefact.Sha256));
    }
}

/// <summary>What staging took for a publication: a file for each action that writes one, and the version's sources.</summary>
public sealed record StagedRelease(IReadOnlyDictionary<StagedFor, StoredContent> Outputs, PublishSources Sources);
