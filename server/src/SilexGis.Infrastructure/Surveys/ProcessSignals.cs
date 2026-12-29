// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Runtime.InteropServices;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// The few process calls of the C library the base library has no equivalent for: a signal other
/// than SIGKILL, a signal to every process at once, and an exit that runs nothing. Linux only; the
/// callers ask first.
/// </summary>
/// <remarks>
/// <see cref="System.Diagnostics.Process.Kill()"/> sends SIGKILL only, and to one process found by a
/// listing taken earlier: a compile that keeps forking refills the listing faster than it can be
/// worked through. <c>kill(-1, SIGKILL)</c> is one call the kernel carries out against every process
/// at once while no new one can be made, which is what ending everything in a container needs.
/// </remarks>
public static class ProcessSignals
{
    public const int SigKill = 9;

    public const int SigTerm = 15;

    public const int SigCont = 18;

    public const int SigStop = 19;

    /// <summary>Sends <paramref name="signal"/> to process <paramref name="pid"/>; false when it failed (it has ended, or is not ours).</summary>
    public static bool Send(int pid, int signal) => pid > 0 && Kill(pid, signal) == 0;

    /// <summary>
    /// Sends SIGKILL to every process this one may signal except itself and process 1, in one call;
    /// answers whether the kernel accepted it. ESRCH — there was no such process — counts as done.
    /// </summary>
    public static bool KillEveryOther()
    {
        if (Kill(-1, SigKill) == 0)
        {
            return true;
        }

        const int noSuchProcess = 3;
        return Marshal.GetLastPInvokeError() == noSuchProcess;
    }

    /// <summary>Ends this process at once with <paramref name="code"/>: no handler, no <c>finally</c>, no flush of anything not yet written.</summary>
    public static void ExitNow(int code) => ExitImmediately(code);

    /// <summary>
    /// The processes this one can see but itself and process 1 that are not zombies, read from
    /// <c>/proc</c>: what is left running in a container. A zombie runs nothing and holds no file.
    /// One that is there and whose state cannot be read counts as running: a process of this account
    /// can take this one's descriptors away, and what cannot be looked at has not ended for that.
    /// </summary>
    public static IReadOnlyList<int> OthersAlive() => OthersAlive("/proc");

    internal static IReadOnlyList<int> OthersAlive(string proc)
    {
        var self = Environment.ProcessId;
        var alive = new List<int>();
        foreach (var entry in Directory.EnumerateDirectories(proc))
        {
            if (!int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid == 1 || pid == self)
            {
                continue;
            }

            // Whether it is there needs no descriptor.
            if (StatField(proc, pid, 0) is { Length: 1 } state ? state is not ("Z" or "X") : Directory.Exists(entry))
            {
                alive.Add(pid);
            }
        }

        return alive;
    }

    /// <summary>The parent of <paramref name="pid"/>, or null once it has ended.</summary>
    public static int? ParentOf(int pid) => StatField(pid, 1) is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parent) ? parent : null;

    /// <summary>The session of <paramref name="pid"/>, or null once it has ended.</summary>
    public static int? SessionOf(int pid) => StatField(pid, 3) is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var session) ? session : null;

    /// <summary>The one-letter state of <paramref name="pid"/> (R, S, D, T, Z …), or null once it has ended.</summary>
    public static char? StateOf(int pid) => StatField(pid, 0) is { Length: 1 } text ? text[0] : null;

    // "pid (name) state ppid pgrp session …": the name may hold spaces and brackets, so the fields
    // are counted from the last closing bracket; field 0 here is the state.
    private static string? StatField(int pid, int index) => StatField("/proc", pid, index);

    private static string? StatField(string proc, int pid, int index)
    {
        try
        {
            var stat = File.ReadAllText(Path.Combine(proc, pid.ToString(CultureInfo.InvariantCulture), "stat"));
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return fields.Length > index ? fields[index] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // Classic platform calls rather than generated ones: both take and give plain integers, which
    // need no marshalling, and the generated kind would need unsafe code switched on for the project.
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Kill(int pid, int signal);

    [DllImport("libc", EntryPoint = "_exit")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern void ExitImmediately(int status);
}
