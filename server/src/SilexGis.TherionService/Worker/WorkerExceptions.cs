// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.TherionService.Worker;

/// <summary>
/// Nobody answered, or what answered was not the installation: a dead connection, a proxy's error
/// page, a server that is starting. Worth trying again.
/// </summary>
public sealed class WorkerUnreachableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The server took the call and said no, and would say it again.</summary>
/// <param name="status">The status it answered.</param>
/// <param name="code">The stable code it gave, when it gave one.</param>
/// <param name="message">What happened, for this worker's log.</param>
public sealed class WorkerRefusedException(int status, string? code, string message) : Exception(message)
{
    public int Status { get; } = status;

    public string? Code { get; } = code;
}

/// <summary>The task is not this worker's any more: nothing further is sent for it.</summary>
public sealed class WorkerTaskGoneException(string message) : Exception(message);

/// <summary>A downloaded file is not the one the task names.</summary>
public sealed class WorkerInputMismatchException(string message) : Exception(message);

/// <summary>Something no later call can mend — the token was refused, the server speaks another protocol: the program ends.</summary>
/// <param name="exitCode">What it ends with (<see cref="WorkerExitCodes"/>).</param>
/// <param name="message">Why.</param>
public sealed class WorkerEndException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>What the worker's program ends with. A launcher's script reads these, so a number keeps its meaning.</summary>
public static class WorkerExitCodes
{
    /// <summary>Done, or nothing to do, or told to stop.</summary>
    public const int Ok = 0;

    /// <summary>It would be offered nothing, or its compiler does not answer.</summary>
    public const int NotReady = 1;

    /// <summary>Wrong arguments or settings.</summary>
    public const int Usage = 2;

    /// <summary>The server refused the token.</summary>
    public const int Unauthorized = 3;

    /// <summary>The server speaks another protocol.</summary>
    public const int Protocol = 4;

    /// <summary>The server could not be reached, or does not take workers.</summary>
    public const int Unreachable = 5;

    /// <summary>One-shot: the task was taken away before it ended.</summary>
    public const int TaskTaken = 6;

    /// <summary>One-shot: the task was run and the step failed; the build says why.</summary>
    public const int StepFailed = 7;

    /// <summary>Nothing waits.</summary>
    public const int NothingWaits = 10;
}
