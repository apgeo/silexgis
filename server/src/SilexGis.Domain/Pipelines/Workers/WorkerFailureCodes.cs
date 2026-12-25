// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>
/// The codes a build worker may give for why a step did not end well: those a compile ends with
/// wherever it runs. Some of the others make the server do something — tell people it has no room for
/// builds, say — and that is not a worker's to bring about.
/// </summary>
public static class WorkerFailureCodes
{
    /// <summary>The codes, in the order a compile can come to them.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        PipelineFailureSentences.CompilerBusy,
        PipelineFailureSentences.RequirementRefused,
        PipelineFailureSentences.StepRefusedInput,
        PipelineFailureSentences.InputRefused,
        SurveyPipelineFailures.ArchiveInvalid,
        SurveyPipelineFailures.ArchiveTooLarge,
        SurveyPipelineFailures.SourceMissing,
        SurveyPipelineFailures.SourceInvalid,
        SurveyPipelineFailures.ConfigRefused,
        SurveyPipelineFailures.CompilerUnavailable,
        SurveyPipelineFailures.CompileFailed,
        SurveyPipelineFailures.OutputMissing,
        PipelineFailureSentences.OutputRefused,
        PipelineFailureSentences.OutputTooLarge,
        PipelineFailureSentences.CompileUnsettled,

        // Not the compile's: the worker itself, told to stop.
        PipelineFailureSentences.WorkerUnavailable,
    ];

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="code"/> may be taken from a worker as the reason of a failure.</summary>
    public static bool IsACompiles(string? code) => code is not null && Known.Contains(code);

    /// <summary>What a failure is recorded as when a worker gave <paramref name="code"/>, or none, for a step that may be tried again.</summary>
    public static string OfTransient(string? code) =>
        code is null ? PipelineFailureSentences.WorkerUnavailable
        : IsACompiles(code) ? code
        : PipelineFailureSentences.WorkerRefused;
}
