// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines;

/// <summary>What the trusted side saw of a step's process or call.</summary>
/// <param name="ExitCode">The exit code; −1 when no exit was seen (the engine stopped waiting).</param>
/// <param name="TimedOut">A timeout fired — the runner's own, or the engine's backstop; never because of a cancel.</param>
/// <param name="CancelRequested">The engine delivered a cancel to this attempt. Never true for a step that is not cancellable: none is delivered to it.</param>
/// <param name="Unsettled">
/// The runner said that something the step started may still be running: the step's folder is kept
/// as it is, and a cancelled attempt says why.
/// </param>
public sealed record LaunchObservation(int ExitCode, bool TimedOut, bool CancelRequested, bool Unsettled = false);

/// <summary>What reading a step's result found.</summary>
public enum ResultReading
{
    /// <summary>There is none.</summary>
    Missing,

    /// <summary>It is too large, not JSON, or does not match the result's schema.</summary>
    Unreadable,

    /// <summary>It names another attempt.</summary>
    WrongAttempt,

    Valid,
}

/// <summary>What checking the outputs a result names found. <paramref name="Problem"/> is null when every one is acceptable.</summary>
public sealed record OutputCheck(string? ProblemCode, string? Problem)
{
    public static OutputCheck Good { get; } = new(null, null);
}

/// <summary>The exit codes the step contract gives a meaning to.</summary>
public static class StepExitCodes
{
    public const int Ok = 0;

    /// <summary>The step will not work on what it was given.</summary>
    public const int RefusedInput = 65;

    /// <summary>An in-process step threw something that was not a refusal.</summary>
    public const int Crashed = 70;

    /// <summary>Written by the launcher, never trusted from the step.</summary>
    public const int TimedOut = 124;

    /// <summary>No exit was seen: the engine stopped waiting.</summary>
    public const int NotSeen = -1;
}

/// <summary>
/// How an attempt ended, decided in one place from what the launcher saw and what the step said.
/// </summary>
/// <param name="Status">The attempt's ending.</param>
/// <param name="ErrorCode">
/// Why it did not succeed; null when it did, and when it was cancelled — but for a cancelled attempt
/// that ended unsettled, which says so.
/// </param>
/// <param name="Message">The fixed sentence for <paramref name="ErrorCode"/>; never the step's own words.</param>
public sealed record StepVerdict(PipelineAttemptStatus Status, string? ErrorCode, string? Message)
{
    /// <summary>
    /// Judges an attempt. The launcher's word goes first — the more pessimistic of the launcher and
    /// the step wins — and the rows are read in order, the first that matches deciding.
    /// </summary>
    /// <remarks>
    /// An exit of 0 with no usable result fails: the result is the step's account of what it wrote,
    /// and without it nothing can be recorded. A non-zero exit fails even beside an <c>ok</c>
    /// result: a step that says it succeeded while its process failed is not believed. A cancel
    /// delivered to the attempt turns any ending that is not a clean success into a cancellation,
    /// so a step that dies of being stopped is not reported as broken; one that finished its work
    /// anyway succeeds, because its outputs are good. A stop whose runner could not confirm that
    /// everything the step started has ended is a cancellation that says so
    /// (<see cref="PipelineFailureSentences.CompileUnsettled"/>): its folder is kept for the
    /// administrator, and the build page is where whoever stopped it learns that.
    /// </remarks>
    public static StepVerdict Judge(LaunchObservation launch, ResultReading reading, StepResult? result, OutputCheck outputs)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(outputs);
        var valid = reading == ResultReading.Valid && result is not null;
        var status = valid ? result!.Status : null;

        if (launch.TimedOut)
        {
            return Failed(PipelineFailureSentences.StepTimeout);
        }

        if (launch.CancelRequested && (launch.ExitCode != StepExitCodes.Ok || !valid))
        {
            return Cancelled(launch.Unsettled);
        }

        if (launch.ExitCode == StepExitCodes.RefusedInput)
        {
            return valid && status == StepContract.StatusRefused
                ? Failed(OwnCode(result!) ?? PipelineFailureSentences.StepRefusedInput)
                : Failed(PipelineFailureSentences.StepRefusedInput);
        }

        if (launch.ExitCode != StepExitCodes.Ok)
        {
            return valid && status != StepContract.StatusOk
                ? Failed(OwnCode(result!) ?? PipelineFailureSentences.StepFailed)
                : Failed(PipelineFailureSentences.StepFailed);
        }

        if (!valid)
        {
            return Failed(PipelineFailureSentences.ResultInvalid);
        }

        if (status == StepContract.StatusCancelled)
        {
            return launch.CancelRequested ? Cancelled(launch.Unsettled) : Failed(PipelineFailureSentences.StepFailed);
        }

        if (status != StepContract.StatusOk)
        {
            return Failed(OwnCode(result!) ?? PipelineFailureSentences.StepFailed);
        }

        if (outputs.ProblemCode is not null)
        {
            return Failed(outputs.ProblemCode);
        }

        return new StepVerdict(PipelineAttemptStatus.Succeeded, null, null);
    }

    /// <summary>The step's own code, when it is of the form SilexGIS's codes have.</summary>
    private static string? OwnCode(StepResult result) =>
        StepContract.IsUsableErrorCode(result.ErrorCode) ? result.ErrorCode : null;

    private static StepVerdict Failed(string code) =>
        new(PipelineAttemptStatus.Failed, code, PipelineFailureSentences.For(code));

    private static StepVerdict Cancelled(bool unsettled) => unsettled
        ? new(PipelineAttemptStatus.Cancelled, PipelineFailureSentences.CompileUnsettled, PipelineFailureSentences.For(PipelineFailureSentences.CompileUnsettled))
        : new(PipelineAttemptStatus.Cancelled, null, null);
}
