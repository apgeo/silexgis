// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>What a survey compiler is asked to compile.</summary>
/// <param name="ProjectDirectory">The run's own copy of the project: the sources and the configuration written around them.</param>
/// <param name="ConfigFileName">The compiler configuration inside <paramref name="ProjectDirectory"/>.</param>
/// <param name="Timeout">How long the compile may take before it is stopped.</param>
/// <param name="SourceDateEpoch">
/// The time the compile's tools stamp their outputs with, in Unix seconds, decided by whoever asks
/// for the compile (<see cref="CompileEpoch"/>). A compile service refuses a request without one; a
/// compiler on this machine uses <see cref="CompileEpoch.Floor"/> in its place, never a clock.
/// </param>
/// <param name="RunsAlone">
/// Whether no other compile runs beside this one in the same container, so that what is counted for
/// the container as a whole — the kernel's kills for want of memory — can be read as this compile's.
/// False unless the asker knows it (a compile service that runs one compile at a time).
/// </param>
public sealed record SurveyCompileRequest(
    string ProjectDirectory, string ConfigFileName, TimeSpan Timeout, long? SourceDateEpoch = null, bool RunsAlone = false);

/// <summary>What a compile produced.</summary>
/// <param name="Succeeded">Whether the compiler finished and said the survey compiled.</param>
/// <param name="ExitCode">The compiler's exit code.</param>
/// <param name="LogText">The compiler's own log.</param>
/// <param name="OutputFiles">The files the compiler wrote, relative to the project directory.</param>
/// <param name="OutputTail">The end of what the compiler printed, for the readers allowed to see it.</param>
/// <param name="IniLinesDropped">The lines of the project's own <c>therion.ini</c> left out before the compile (<see cref="TherionIni"/>).</param>
/// <param name="Resources">What the side that ran the compile knows of it: its time, the limits and what confined it; null when it said nothing.</param>
/// <param name="OutputRoot">
/// The directory the names of <paramref name="OutputFiles"/> are relative to when it is not the
/// project: the answer folder of a compile service that compiled the project in place, which moved
/// the outputs there out of the compile's reach. Null: the project.
/// </param>
public sealed record SurveyCompileResult(
    bool Succeeded, int ExitCode, string LogText, IReadOnlyList<string> OutputFiles, string OutputTail, int IniLinesDropped = 0,
    StepResourceSummary? Resources = null, string? OutputRoot = null);

/// <summary>
/// A compile ran out of its time and was stopped. <see cref="Resources"/> is what the side that ran
/// it measured until then — the launcher's processor time, peak memory and processes — so that a
/// compile stopped for its time still says what it used; null when nothing measured it.
/// </summary>
public sealed class SurveyCompileTimeoutException(string message, StepResourceSummary? resources = null) : TimeoutException(message)
{
    /// <summary>What was measured of the compile until it was stopped, as the launcher reported it; null when nothing was.</summary>
    public StepResourceSummary? Resources { get; } = resources;
}

/// <summary>
/// A compile was stopped because its directory grew past what a run may hold while it ran
/// (<see cref="SurveyCompilerOptions.RunCap"/>): a brake on a compile that writes without end, so one
/// compile cannot fill the disk every other compile shares.
/// </summary>
public sealed class SurveyCompileRunTooLargeException(string message) : Exception(message);

/// <summary>
/// A compile ended in a way that leaves open whether something it started still runs, and nothing
/// could confirm that nothing does. Its directory must then be neither read, nor moved from, nor
/// deleted: a process still running there can swap a link in between any check and the use that
/// follows. Whoever catches this leaves the directory where it is; it is removed once nothing can
/// run any more (a compile service's restart, which ends every process of its container).
/// </summary>
public sealed class SurveyCompileUnsettledException(string message) : Exception(message);

/// <summary>Where a running compile has got to, in the compiler's own words, and how far along.</summary>
/// <param name="Stage">The stage in English words.</param>
/// <param name="Percent">How far along the compile is.</param>
/// <param name="Code">The stage as a code of <see cref="StepProgressCodes"/>, when it is one of theirs.</param>
public sealed record SurveyCompileProgress(string Stage, int Percent, string? Code = null);

/// <summary>
/// Waits, once a compile has ended — by its exit, its deadline or a stop — until nothing of it can
/// still run, before anything it wrote is opened. <paramref name="run"/> is how the run ended, a
/// stopped run's included (with the launcher's report when it left one); null when nothing of how it
/// ended is known — the caller's own deadline fired, or the run never started.
/// </summary>
public delegate Task CompileSettling(TherionRun? run, CancellationToken ct);

/// <summary>
/// What compiles a survey uploaded from a field device into models and drawings.
/// </summary>
/// <remarks>
/// A seam rather than a class because where the compiler runs is the installation's choice: not at
/// all, in a container of its own beside the application, or as a program on the same machine —
/// and a compiler fed a survey a phone sent is a program running over untrusted input, so which of
/// those an installation trusts is not this code's to decide. Every installation that has not
/// chosen gets the one that compiles nothing.
/// </remarks>
public interface ISurveyCompiler
{
    /// <summary>Whether this installation can compile at all.</summary>
    bool IsAvailable { get; }

    /// <summary>The compiler and its version, such as <c>therion 6.3.4</c>, or null when there is none.</summary>
    string? Version { get; }

    /// <summary>
    /// Whether a compile can read and write nothing but the project it is given: a sandbox on this
    /// machine, or a compiler of its own elsewhere. Unknown compilers are taken as not confined.
    /// </summary>
    bool Confined => false;

    /// <summary>
    /// A fingerprint of the programs a compile runs besides Therion, or null when it is not known.
    /// Two compiles by one Therion version among different programs are not the same compile.
    /// </summary>
    string? Environment => null;

    /// <summary>
    /// How many compiles it honours at once. More than this sent to it would wait inside it, and so
    /// inside their own deadlines; a compiler that says nothing honours one.
    /// </summary>
    int Slots => 1;

    /// <summary>
    /// Whether one compile cannot read, write or signal another running beside it. Only then may
    /// more than one run at once; unknown compilers are taken as not keeping them apart.
    /// </summary>
    bool IsolatesCompiles => false;

    /// <summary>What confines its compiles, as far as it says; null when it says nothing.</summary>
    ConfinementFacts? Confinement => null;

    /// <summary>
    /// Whether a compile's result carries the processor, memory and input/output figures of the
    /// process that waited for it — the compile launcher's. Unknown compilers measure nothing.
    /// </summary>
    bool MeasuresResources => false;

    /// <summary>
    /// Whether projects are made in place now, in a directory it shares with the application, rather
    /// than sent (<see cref="ProjectPlaceFor"/>). Unknown compilers are sent every project.
    /// </summary>
    bool PathModeInUse => false;

    /// <summary>
    /// Where the project of the attempt <paramref name="attemptId"/> must be made so that it need not
    /// be sent, or null for anywhere. Once a compile of a project made there has been asked for, the
    /// caller reads, walks and deletes nothing in it: it reads what the result's
    /// <see cref="SurveyCompileResult.OutputRoot"/> holds, and gives the place back with
    /// <see cref="ReleaseProjectPlaceAsync"/>.
    /// </summary>
    string? ProjectPlaceFor(Guid attemptId) => null;

    /// <summary>
    /// Says that the place <see cref="ProjectPlaceFor"/> gave for <paramref name="attemptId"/> is
    /// compiled in no longer and that its project is gone. False when that could not be confirmed:
    /// the caller then deletes nothing there.
    /// </summary>
    Task<bool> ReleaseProjectPlaceAsync(Guid attemptId, CancellationToken ct) => Task.FromResult(true);

    Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct);
}

/// <summary>
/// The compiler of an installation that has none: uploads are archived and their archive read, and
/// the run says plainly that nothing was compiled.
/// </summary>
public sealed class NoSurveyCompiler : ISurveyCompiler
{
    public bool IsAvailable => false;

    public string? Version => null;

    public Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
        throw new InvalidOperationException("This installation has no survey compiler; ask IsAvailable first.");
}
