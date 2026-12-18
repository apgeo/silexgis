// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What a repository's build made its survey upload from, written into the upload's options: the
/// fields every upload's run reads, and the build's own. Their presence is also what marks an
/// upload as a build's, which is not run again on its own.
/// </summary>
/// <param name="Compile">Whether the build compiled the commit; false for a commit archived and not compiled.</param>
/// <param name="Outputs">The outputs taken, by catalogue name.</param>
/// <param name="MapScale">The drawings' scale, as 1 to this.</param>
/// <param name="PipelineRunId">The run the upload is the build of.</param>
/// <param name="Commit">The commit built.</param>
/// <param name="Thconfig">The repository's Therion configuration, relative to its root.</param>
/// <param name="OutputIds">The id each output is known by, by catalogue name.</param>
/// <param name="TargetId">The definition's target the build made.</param>
/// <param name="DefinitionHash">The hash of the definition the build was planned from.</param>
public sealed record RepositoryBuildOptions(
    bool Compile,
    IReadOnlyList<string> Outputs,
    int MapScale,
    Guid PipelineRunId,
    string Commit,
    string Thconfig,
    IReadOnlyDictionary<string, string>? OutputIds = null,
    string? TargetId = null,
    string? DefinitionHash = null)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>The build's options as an upload recorded them, or null when they are not a build's.</summary>
    public static RepositoryBuildOptions? Read(string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize<RepositoryBuildOptions>(json, JsonSerializerOptions.Web);
            return read is { Commit.Length: > 0 } && read.PipelineRunId != Guid.Empty ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
