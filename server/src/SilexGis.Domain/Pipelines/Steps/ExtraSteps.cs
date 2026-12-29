// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Steps;

/// <summary>A step a definition adds after the compile of one of its targets. It makes one file.</summary>
/// <param name="Id">The step's name, which is also the id its file has in the release.</param>
/// <param name="Uses">A name of <see cref="ExtraSteps"/>.</param>
/// <param name="Target">The target it belongs to.</param>
/// <param name="Needs">The steps it runs after, those whose files it takes included.</param>
/// <param name="Outputs">The target's outputs it is given, by id; null for every one.</param>
/// <param name="Steps">The earlier steps whose files it is given.</param>
public sealed record PipelineExtraStep(
    string Id,
    string Uses,
    string Target,
    IReadOnlyList<string> Needs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Outputs,
    IReadOnlyList<string> Steps)
{
    /// <summary>For <see cref="ExtraSteps.Shell"/>: what it runs and where; null for every other step.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShellCommand? Command { get; init; }
}

/// <summary>Commands a step runs.</summary>
/// <param name="Image">The operator's name for the image they run in; never an image's address.</param>
/// <param name="Script">The commands, for <c>/bin/sh</c>, which stops at the first that fails.</param>
/// <param name="Seconds">How long they may take; null for as long as the operator allows.</param>
public sealed record ShellCommand(
    string Image,
    string Script,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? Seconds);

/// <summary>
/// The steps a definition can add after its compiles: a closed catalogue. Each reads only what the
/// build has already made, and all but <see cref="Shell"/> run inside the application and start no
/// program.
/// </summary>
/// <remarks>
/// A step's file is kept with the release to be downloaded by whoever may see the release. It is
/// never written into a cave and never served by a public share, whatever it holds.
/// </remarks>
public static class ExtraSteps
{
    /// <summary>One ZIP of the target's outputs, and of the files of earlier steps.</summary>
    public const string Bundle = "files.bundle";

    /// <summary>A table of the survey's closed loops and their errors, from the compiler's log.</summary>
    public const string Loops = "survey.loops";

    /// <summary>
    /// Commands in an image the operator chose, run by a service of its own with no network. Off until
    /// the operator lists an image and an administrator allows the repository.
    /// </summary>
    public const string Shell = "run.shell";

    /// <summary>The most characters of commands one step may have.</summary>
    public const int MaxScript = 8000;

    /// <summary>The longest a definition may ask its commands to run, in seconds; the operator may allow less.</summary>
    public const int MaxSeconds = 3600;

    /// <summary>The most steps one definition may add.</summary>
    public const int MaxSteps = 8;

    /// <summary>The folder of a release's files that steps write to, which no output of a compile is in.</summary>
    public const string Folder = "files/step-files/";

    /// <summary>The catalogue: each step with the ending of the file it makes.</summary>
    public static IReadOnlyDictionary<string, string> Extensions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Bundle] = ".zip",
        [Loops] = ".csv",
        [Shell] = ".zip",
    };

    /// <summary>Where the file of step <paramref name="id"/> is among its build's files.</summary>
    public static string PathOf(string id, string uses) => Folder + id + Extensions[uses];

    /// <summary>Whether a file of a release was made by such a step and not by its compile.</summary>
    public static bool IsStepFile(string? path) => path?.StartsWith(Folder, StringComparison.Ordinal) == true;
}
