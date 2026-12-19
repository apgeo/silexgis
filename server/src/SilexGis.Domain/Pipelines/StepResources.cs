// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What one attempt of a step used and how it ended, as far as the side that ran it could
/// measure: <c>resources.json</c>, <see cref="StepContract.ResourcesSchema"/>. Stored on the step
/// and on its attempt. A figure nobody measured is null, never zero.
/// </summary>
/// <remarks>
/// Every figure here is about the step's own processes. A counter of the whole container a step
/// ran in (its cgroup's peak memory, CPU or I/O) is shared with whatever else ran there and is
/// never put in a step's summary — the one container figure kept is how many processes the kernel
/// killed for memory while the step ran (<see cref="StepContainerFigures"/>).
/// </remarks>
/// <param name="Schema"><see cref="StepContract.ResourcesSchema"/>.</param>
/// <param name="Source">
/// Who measured: <see cref="SourceWait4"/> (a launcher that waited for the step's process),
/// <see cref="SourceRunner"/> (the runner's own stopwatch and what it saw), or
/// <see cref="SourceStep"/> (a file the step wrote itself, which is informational only).
/// </param>
/// <param name="WallMs">How long it ran, in milliseconds.</param>
/// <param name="UserMs">Processor time in user mode, in milliseconds.</param>
/// <param name="SysMs">Processor time in the kernel, in milliseconds.</param>
/// <param name="MaxRssKiB">The resident memory of the largest single process of the step's tree, in KiB — not the tree's sum.</param>
/// <param name="MinorFaults">Page faults served without reading the disk.</param>
/// <param name="MajorFaults">Page faults that read the disk.</param>
/// <param name="BlockInKiB">What was read from block devices, in KiB.</param>
/// <param name="BlockOutKiB">What was written to block devices, in KiB.</param>
/// <param name="ExitCode">The step's exit code; at the close, the one the engine observed.</param>
/// <param name="Signal">The signal that ended the step's process, if one did.</param>
/// <param name="KilledBy">
/// Why it was stopped from outside: one of <see cref="KilledByReasons"/>, or null when it was not.
/// Not attested when it is read from the signal that ended the step (a CPU, file-size or memory
/// reason): a process of the step itself can send that signal, which relabels a failure but can
/// never turn one into a success.
/// </param>
/// <param name="Limits">The limits it ran under.</param>
/// <param name="Confinement">What confined it.</param>
/// <param name="OutputBytes">The bytes of output the engine stored for it; always the engine's figure.</param>
/// <param name="LeftoverProcesses">How many processes the launcher ended after the step's own process had exited.</param>
/// <param name="LeftoversRemaining">How many were still alive when the launcher gave up; only zero means nothing of the step runs.</param>
/// <param name="Container">Figures of the container that are attributable to the step.</param>
/// <param name="Started">False when the launcher could not start the step at all.</param>
public sealed record StepResourceSummary(
    string Schema,
    string Source,
    long? WallMs,
    long? UserMs,
    long? SysMs,
    long? MaxRssKiB,
    long? MinorFaults,
    long? MajorFaults,
    long? BlockInKiB,
    long? BlockOutKiB,
    int? ExitCode,
    int? Signal,
    string? KilledBy,
    StepResourceLimits? Limits,
    StepConfinement? Confinement,
    long? OutputBytes,
    int? LeftoverProcesses,
    int? LeftoversRemaining,
    StepContainerFigures? Container,
    bool? Started = null)
{
    public const string SourceWait4 = "wait4";

    public const string SourceRunner = "runner";

    public const string SourceStep = "step";

    public const string KilledByTimeout = "timeout";

    public const string KilledByCancel = "cancelled";

    public const string KilledByCpu = "cpu";

    public const string KilledByFileSize = "file-size";

    /// <summary>
    /// The container the compile ran in ran out of memory while the compile was being ended — the
    /// container's own count, not the compile's, so where the application compiles in its own
    /// container something else there may have used the memory.
    /// </summary>
    public const string KilledByMemory = "oom";

    public const string KilledByDisk = "disk";

    /// <summary>The compile started more processes and threads than one compile may hold, and the launcher ended all of them.</summary>
    public const string KilledByProcesses = "processes";

    /// <summary>Every value <see cref="Source"/> may take.</summary>
    public static IReadOnlyList<string> Sources { get; } = [SourceWait4, SourceRunner, SourceStep];

    /// <summary>Every reason <see cref="KilledBy"/> may give.</summary>
    public static IReadOnlyList<string> KilledByReasons { get; } =
        [KilledByTimeout, KilledByCancel, KilledByCpu, KilledByFileSize, KilledByMemory, KilledByDisk, KilledByProcesses];

    /// <summary>A summary that says only who wrote it; every figure unknown.</summary>
    public static StepResourceSummary Empty(string source) =>
        new(StepContract.ResourcesSchema, source, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
}

/// <summary>The limits a step ran under; null where none was set.</summary>
/// <param name="AddressSpaceBytes">The address space each process may use.</param>
/// <param name="CpuSeconds">The processor time the step's own process may use.</param>
/// <param name="FileSizeBytes">The largest file it may write.</param>
/// <param name="TimeoutSeconds">How long it may run.</param>
public sealed record StepResourceLimits(long? AddressSpaceBytes, long? CpuSeconds, long? FileSizeBytes, long? TimeoutSeconds);

/// <summary>What confined a step.</summary>
/// <param name="Mechanism"><see cref="Landlock"/>, <see cref="Bubblewrap"/> or <see cref="None"/>.</param>
/// <param name="Abi">The Landlock ABI the kernel gave, where it is known.</param>
/// <param name="Scopes">What else Landlock fenced besides files: of <see cref="ScopeNames"/>.</param>
public sealed record StepConfinement(string Mechanism, int? Abi, IReadOnlyList<string> Scopes)
{
    public const string Landlock = "landlock";

    public const string Bubblewrap = "bwrap";

    public const string None = "none";

    public const string ScopeSignal = "signal";

    public const string ScopeAbstractUnixSocket = "abstract-unix-socket";

    public const string ScopeTcp = "tcp";

    /// <summary>Every value <see cref="Mechanism"/> may take.</summary>
    public static IReadOnlyList<string> Mechanisms { get; } = [Landlock, Bubblewrap, None];

    /// <summary>Every scope a confinement may name.</summary>
    public static IReadOnlyList<string> ScopeNames { get; } = [ScopeSignal, ScopeAbstractUnixSocket, ScopeTcp];
}

/// <summary>Container-wide figures read over the time one step ran.</summary>
/// <param name="OomKillsDelta">
/// How many processes the kernel killed for memory in the whole container while the step ran: the
/// container's own counter, so beside another step running in the same container it counts that
/// one's processes too, and says nothing about this step alone.
/// </param>
public sealed record StepContainerFigures(int? OomKillsDelta);
