// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using SilexGis.Domain.Pipelines.Checks;

namespace SilexGis.Domain.Pipelines.Stages;

/// <summary>
/// A named place between a build and what the cave shows, as a definition describes it: a person
/// moves a release there, and it says who may and what the release must have passed.
/// </summary>
/// <param name="Id">The stage's name; <see cref="StageRules.Live"/> for the conditions of publishing itself.</param>
/// <param name="Title">What people call it; null for its name.</param>
/// <param name="Who"><c>publish</c>: whoever may publish the link's releases; <c>build</c>: whoever may start its builds.</param>
/// <param name="Checks"><c>passed</c>: no check of the release may hold it back; <c>any</c>: whatever they said.</param>
/// <param name="Needs">The stages the release must have been in.</param>
public sealed record PipelineStageRule(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Title,
    string Who,
    string Checks,
    IReadOnlyList<string> Needs);

/// <summary>What keeps a release from a stage.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Stages">For stages it has not been in: which.</param>
public sealed record StageRefusal(string Code, IReadOnlyList<string> Stages)
{
    /// <summary>What it says to a person who reads the answer itself.</summary>
    public string Detail => Code == StageRules.StageNeeded
        ? $"The pipeline file asks that this release is moved to {string.Join(", ", Stages)} first."
        : "The pipeline file asks that every check of this release passes.";
}

/// <summary>What a stage asks of a release, decided from what the release itself was defined with.</summary>
/// <remarks>
/// <para>
/// A stage is a mark on a release: moving a release to one writes nothing into a cave and gives
/// nobody a right they do not have. <see cref="Live"/> is not moved to but published to, by whoever
/// may publish; listing it only adds conditions.
/// </para>
/// <para>
/// The conditions are a help to the people who work on a survey and no fence against them: whoever
/// may change the pipeline file may change them. What protects a cave is the right to publish.
/// </para>
/// </remarks>
public static class StageRules
{
    /// <summary>What the cave shows. A release gets there by being published, never by a move.</summary>
    public const string Live = "live";

    /// <summary>The name the newest release's files are asked for by; not a stage anybody can define.</summary>
    public const string Preview = "preview";

    public const string WhoPublish = "publish";

    public const string WhoBuild = "build";

    public const string ChecksPassed = "passed";

    public const string ChecksAny = "any";

    /// <summary>The most stages one definition may have, the conditions of publishing included.</summary>
    public const int MaxStages = 8;

    /// <summary>The release's definition has no stage of that name.</summary>
    public const string Unknown = "pipeline_stage.unknown";

    /// <summary>A release is published to live, not moved there.</summary>
    public const string LivePublished = "pipeline_stage.live_is_published";

    /// <summary>The release has not been in a stage it must have been in.</summary>
    public const string StageNeeded = "pipeline_stage.stage_needed";

    /// <summary>A check of the release failed or could not be made, and the stage asks that all passed.</summary>
    public const string ChecksNeeded = "pipeline_stage.checks_needed";

    /// <summary>The release is where the stage points already.</summary>
    public const string AlreadyThere = "pipeline_stage.already_there";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// What keeps a release with <paramref name="checks"/> that has been in <paramref name="been"/>
    /// from <paramref name="stage"/>; null when nothing does.
    /// </summary>
    public static StageRefusal? Refusal(PipelineStageRule stage, string? checks, IReadOnlySet<string> been)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(been);
        var missing = stage.Needs.Where(n => !been.Contains(n)).ToList();
        return missing.Count > 0 ? new StageRefusal(StageNeeded, missing)
            : stage.Checks != ChecksAny && CheckReport.Blocks(checks) ? new StageRefusal(ChecksNeeded, [])
            : null;
    }

    /// <summary>The stages a release keeps of its own definition, as stored.</summary>
    public static string Write(IReadOnlyList<PipelineStageRule>? stages) => JsonSerializer.Serialize(stages ?? [], Json);

    /// <summary>The stages of a release; none when it has none.</summary>
    /// <remarks>
    /// Anything that is not what was written is refused rather than read as none: a release whose
    /// conditions cannot be read would otherwise be published without them.
    /// </remarks>
    public static IReadOnlyList<PipelineStageRule> Read(string stages)
    {
        var read = JsonSerializer.Deserialize<IReadOnlyList<PipelineStageRule?>>(stages, Json) ?? [];
        return [.. read.Select(s => s is { Id: not null, Who: not null, Checks: not null, Needs: not null }
            ? s
            : throw new JsonException("A release's stages are not what its build recorded."))];
    }
}
