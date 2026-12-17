// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What a repository's build asks its survey upload's run to do, written into the upload's
/// options: the fields every upload's run reads, and the build's own.
/// </summary>
/// <param name="Compile">Always true: a build that compiles nothing is not asked for.</param>
/// <param name="Outputs">The outputs to take, by catalogue name; these names are also the outputs' ids.</param>
/// <param name="MapScale">The drawings' scale, as 1 to this.</param>
/// <param name="PipelineRunId">The run the upload is the build of.</param>
/// <param name="Commit">The commit compiled.</param>
/// <param name="Thconfig">The repository's Therion configuration, relative to its root.</param>
public sealed record RepositoryBuildOptions(
    bool Compile, IReadOnlyList<string> Outputs, int MapScale, Guid PipelineRunId, string Commit, string Thconfig)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>The build's options as an upload recorded them, or null when they are not a build's.</summary>
    public static RepositoryBuildOptions? Read(string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize<RepositoryBuildOptions>(json, JsonSerializerOptions.Web);
            return read is { Thconfig.Length: > 0, Commit.Length: > 0 } && read.PipelineRunId != Guid.Empty ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
