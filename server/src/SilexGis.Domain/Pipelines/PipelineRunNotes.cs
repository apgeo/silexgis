// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What a build's steps say the reader should know once they have run: the one place a step's
/// findings become notes on its build, after the plan's own warnings.
/// </summary>
public static class PipelineRunNotes
{
    /// <summary>The compiles and the release step were all reused: the release an earlier build recorded stands.</summary>
    public const string Unchanged = "pipeline.unchanged";

    /// <summary>The reading of what the build reads could not tell, so the whole commit is its key.</summary>
    public const string CacheWholeCommit = "pipeline.cache_whole_commit";

    /// <summary>The build is set to compile every commit, whatever the reading found.</summary>
    public const string EveryCommit = "pipeline.every_commit";

    /// <summary>Compiling the same files again gave different outputs.</summary>
    public const string OutputsNotRepeatable = "pipeline.outputs_not_repeatable";

    /// <summary>
    /// The member of a compile's result data that counts the lines of the repository's own
    /// <c>therion.ini</c> left out of the build; more than none is a note on the build.
    /// </summary>
    public const string IniLinesDroppedMember = "therionIniLinesDropped";

    /// <summary>A check of the build failed, so its release is not published by itself.</summary>
    public const string CheckFailed = "pipeline.check_failed";

    /// <summary>A check of the build found more than it was told to pass over, and does not hold it back.</summary>
    public const string CheckWarned = "pipeline.check_warned";

    /// <summary>A check of the build could not be made.</summary>
    public const string CheckNotMade = "pipeline.check_not_made";

    /// <summary>The member of a step's result data that the engine writes and a step may not.</summary>
    public const string EngineMember = "engine";

    /// <summary>
    /// The notes of a build's steps, each once, in a fixed order: outputs missing, outputs
    /// skipped, lines of the repository's <c>therion.ini</c> left out (with the first count a
    /// compile gave), what the build's checks said, nothing changed, every commit or the whole commit as the key, outputs not repeatable.
    /// </summary>
    public static IReadOnlyList<PipelineProblem> For(IReadOnlyCollection<PipelineStepRun> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var succeeded = steps.Where(s => s.Status == PipelineStatus.Succeeded).OrderBy(s => s.Position).ToList();
        var notes = new List<PipelineProblem>();
        if (succeeded.Any(s => Data(s) is { } data && Text(data, "warning") == PipelinePlanner.OutputsMissingWarning))
        {
            notes.Add(new PipelineProblem(PipelinePlanner.OutputsMissingWarning, SurveyPipelineNotes.OutputsMissing));
        }

        if (succeeded.Any(s => Data(s) is { } data && Text(data, "warning") == PipelinePlanner.OutputsSkippedWarning))
        {
            notes.Add(new PipelineProblem(PipelinePlanner.OutputsSkippedWarning, SurveyPipelineNotes.OutputsSkipped));
        }

        if (succeeded.Select(IniLinesDropped).FirstOrDefault(n => n > 0) is var dropped and > 0)
        {
            notes.Add(new PipelineProblem(PipelinePlanner.TherionIniLinesDroppedWarning, SurveyPipelineNotes.TherionIniLinesDropped(dropped)));
        }

        var checks = succeeded.Where(s => IdOf(s) == "quality.check").SelectMany(s => CheckReport.OfResultData(s.ResultData)).ToList();
        if (checks.Any(c => c.Outcome == CheckResult.Failed))
        {
            notes.Add(new PipelineProblem(CheckFailed, "A check of this build failed, so the build is not published by itself. The build's checks say what was found."));
        }

        if (checks.Any(c => c.Outcome == CheckResult.NotMade))
        {
            notes.Add(new PipelineProblem(CheckNotMade, "A check of this build could not be made. If it may fail a build, this one is not published by itself."));
        }

        if (checks.Any(c => c.Outcome == CheckResult.Warned))
        {
            notes.Add(new PipelineProblem(CheckWarned, "A check of this build found something to look at. The build's checks say what."));
        }

        // A reused release step alone is not "nothing changed": with a compile that ran, the same
        // outputs came of other inputs. All reused means the release that stands is still the newest.
        var compiles = succeeded.Where(s => IdOf(s) == "therion.compile").ToList();
        if (compiles.Count > 0 && compiles.All(s => s.Reused) && succeeded.Any(s => IdOf(s) == "release.record" && s.Reused))
        {
            notes.Add(new PipelineProblem(
                Unchanged, "Nothing this survey reads has changed. The release an earlier build recorded stands; no new one was recorded."));
        }

        foreach (var reading in succeeded.Where(s => IdOf(s) == "therion.inputs").Select(Data).OfType<JsonElement>())
        {
            if (reading.TryGetProperty("complete", out var complete) && complete.ValueKind == JsonValueKind.False)
            {
                notes.Add(Text(reading, "reason") == TherionInputs.Policy
                    ? new PipelineProblem(EveryCommit, "This survey is set to compile every commit, so it was compiled whether or not anything it reads has changed.")
                    : new PipelineProblem(CacheWholeCommit, "SilexGIS could not tell which files this build reads, so it compiles again on every commit."));
                break;
            }
        }

        if (succeeded.Any(s => Data(s) is { } data && Differing(data) > 0))
        {
            notes.Add(new PipelineProblem(
                OutputsNotRepeatable, "Compiling the same files again gave different outputs. The build is kept; tell the administrator."));
        }

        return [.. notes.DistinctBy(n => n.Code)];
    }

    /// <summary>How many files differed when the engine compared the step with an earlier equal one; 0 when it did not.</summary>
    public static int Differing(JsonElement data) =>
        data.TryGetProperty(EngineMember, out var engine) && engine.ValueKind == JsonValueKind.Object
        && engine.TryGetProperty("determinism", out var determinism) && determinism.ValueKind == JsonValueKind.Object
        && determinism.TryGetProperty("differing", out var differing) && differing.TryGetInt32(out var count)
            ? count
            : 0;

    private static int IniLinesDropped(PipelineStepRun step) =>
        Data(step) is { } data && data.TryGetProperty(IniLinesDroppedMember, out var dropped)
        && dropped.ValueKind == JsonValueKind.Number && dropped.TryGetInt32(out var count)
            ? count
            : 0;

    private static string? IdOf(PipelineStepRun step) =>
        StepTypeName.TryParse(step.StepType, out var id, out _) ? id : null;

    private static JsonElement? Data(PipelineStepRun step)
    {
        if (step.ResultData is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(step.ResultData);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
