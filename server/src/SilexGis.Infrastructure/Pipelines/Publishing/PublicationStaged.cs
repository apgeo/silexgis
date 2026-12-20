// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// One file in the file store that a publication took for one of its actions and that no row owns
/// yet, as its row lists it: where it is, which release file it holds, and the action it was taken for.
/// </summary>
/// <remarks>
/// One file per action, never one per hash: two things written from one release file each get a
/// stored file of their own, so removing one thing can never remove the other's content.
/// </remarks>
public sealed record StagedFile(string Target, string Output, PipelineSlotRole Role, PublishActionKind Kind, string Sha256, string Path)
{
    public StagedFor Key => new(Target, Output, Role, Kind, Sha256);
}

/// <summary>Reads and writes the list of staged files on a publication's row.</summary>
public static class PublicationStaged
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static IReadOnlyList<StagedFile> Read(PipelinePublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        return Read(publication.Staged);
    }

    public static IReadOnlyList<StagedFile> Read(string? staged)
    {
        if (string.IsNullOrWhiteSpace(staged))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<StagedFile>>(staged, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Write(IEnumerable<StagedFile> files) => JsonSerializer.Serialize(files.ToList(), Json);
}
