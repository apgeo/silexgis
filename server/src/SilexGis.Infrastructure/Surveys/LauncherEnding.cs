// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Ends one run's compile launcher from the server's side, when the launcher has not ended its
/// compile by itself in time: after the grace a stop gives it, or at the runner's net.
/// </summary>
/// <remarks>
/// <para>
/// The launcher is the subreaper of everything its compile started, so while it lives, every one of
/// those processes is its descendant, however it detached itself. Killed outright, it ends nothing:
/// the compile's first process dies with it, and the rest are handed to the container's init or the
/// machine's, out of anyone's reach by ancestry. So it is asked first with SIGTERM — which it takes
/// as a stop, ending the compile and what it left and writing its report — and given
/// <c>termWait</c> to go. If it is still there, it is stopped (SIGSTOP), then every process
/// descended from it is stopped round after round until a round finds no new one, all of them are
/// killed, and the launcher last. Whether that left no living descendant is
/// <see cref="EndedByAncestry"/>.
/// </para>
/// <para>
/// The session of the compile's first process (the launcher starts it with a session of its own) is
/// noted as soon as the launcher is found, so that what stays in it can be ended afterwards, when
/// ancestry no longer tells anything.
/// </para>
/// <para>
/// The launcher is found as the child of this process whose argument list names the run's report,
/// which is unique to the run. A process of the compile can neither be this process's child nor
/// have its parent changed to it.
/// </para>
/// </remarks>
internal sealed class LauncherEnding(string report, TimeSpan termWait)
{
    private readonly Lock gate = new();
    private readonly HashSet<int> sessions = [];
    private Task ending = Task.CompletedTask;
    private bool started;
    private bool closed;

    /// <summary>Whether an ending from here found the launcher alive and left no living process descended from it.</summary>
    public bool EndedByAncestry { get; private set; }

    /// <summary>
    /// Ends the launcher (once, however often it is asked) and then cancels <paramref name="source"/>;
    /// does nothing once <see cref="Close"/> was called. Returns at once: the work runs on the pool.
    /// </summary>
    public void EndThenCancel(CancellationTokenSource source)
    {
        lock (gate)
        {
            if (closed)
            {
                return;
            }

            if (!started)
            {
                started = true;
                ending = Task.Run(End);
            }

            ending = ending.ContinueWith(
                _ =>
                {
                    try
                    {
                        source.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The run is over.
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>No ending starts after this: the library's call has ended.</summary>
    public void Close()
    {
        lock (gate)
        {
            closed = true;
        }
    }

    /// <summary>Completes once any ending under way has finished.</summary>
    public Task Settled()
    {
        lock (gate)
        {
            return ending;
        }
    }

    /// <summary>
    /// Kills, round after round, every living process in the sessions noted while the launcher
    /// lived, until none is left or <paramref name="limit"/> has passed; answers whether none is left.
    /// True at once when none was noted.
    /// </summary>
    public async Task<bool> EndSessionsAsync(TimeSpan limit)
    {
        int[] noted;
        lock (gate)
        {
            noted = [.. sessions];
        }

        if (noted.Length == 0 || !OperatingSystem.IsLinux())
        {
            return true;
        }

        var deadline = DateTime.UtcNow + limit;
        while (true)
        {
            var left = ProcessSignals.OthersAlive().Where(p => ProcessSignals.SessionOf(p) is { } s && noted.Contains(s)).ToList();
            if (left.Count == 0)
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            foreach (var pid in left)
            {
                ProcessSignals.Send(pid, ProcessSignals.SigKill);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), CancellationToken.None);
        }
    }

    private async Task End()
    {
        if (!OperatingSystem.IsLinux() || Find() is not { } launcher)
        {
            return;
        }

        NoteSessions(launcher);
        ProcessSignals.Send(launcher, ProcessSignals.SigTerm);
        var deadline = DateTime.UtcNow + termWait;
        while (DateTime.UtcNow < deadline && Alive(launcher))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), CancellationToken.None);
        }

        if (!Alive(launcher))
        {
            return;
        }

        // Stopped first, so that it neither reaps nor is replaced while its tree is read.
        ProcessSignals.Send(launcher, ProcessSignals.SigStop);
        NoteSessions(launcher);
        var stoppedOnes = new HashSet<int>();
        for (var round = 0; round < 1000; round++)
        {
            var fresh = Descendants(launcher).Where(stoppedOnes.Add).ToList();
            if (fresh.Count == 0)
            {
                break;
            }

            foreach (var pid in fresh)
            {
                ProcessSignals.Send(pid, ProcessSignals.SigStop);
            }
        }

        foreach (var pid in Descendants(launcher))
        {
            ProcessSignals.Send(pid, ProcessSignals.SigKill);
        }

        // A killed process stays listed, as a zombie, until its parent reaps it; only one still
        // running counts. The launcher, stopped, reaps nothing meanwhile.
        var waitUntil = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        var living = Descendants(launcher).Count;
        while (living > 0 && DateTime.UtcNow < waitUntil)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), CancellationToken.None);
            living = Descendants(launcher).Count;
        }

        // The launcher is stopped and there, so a parent that cannot be read for it says that nothing
        // could be read for the others either, and none found then means nothing.
        EndedByAncestry = living == 0 && ProcessSignals.ParentOf(launcher) is not null;
        ProcessSignals.Send(launcher, ProcessSignals.SigKill);
    }

    /// <summary>This process's child whose arguments name the report; null when it has gone.</summary>
    private int? Find()
    {
        var self = Environment.ProcessId;
        foreach (var pid in ProcessSignals.OthersAlive())
        {
            if (ProcessSignals.ParentOf(pid) != self)
            {
                continue;
            }

            try
            {
                var arguments = File.ReadAllText(Path.Combine("/proc", pid.ToString(CultureInfo.InvariantCulture), "cmdline")).Split('\0');
                if (arguments.Contains(report, StringComparer.Ordinal))
                {
                    return pid;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Ended meanwhile.
            }
        }

        return null;
    }

    private void NoteSessions(int launcher)
    {
        foreach (var pid in ProcessSignals.OthersAlive())
        {
            if (ProcessSignals.ParentOf(pid) == launcher && ProcessSignals.SessionOf(pid) is { } session && session == pid)
            {
                lock (gate)
                {
                    sessions.Add(session);
                }
            }
        }
    }

    private static bool Alive(int pid) => ProcessSignals.StateOf(pid) is { } state && state != 'Z' && state != 'X';

    /// <summary>The living processes descended from <paramref name="root"/>, read from /proc.</summary>
    private static List<int> Descendants(int root)
    {
        var parents = new Dictionary<int, int>();
        foreach (var pid in ProcessSignals.OthersAlive())
        {
            if (ProcessSignals.ParentOf(pid) is { } parent)
            {
                parents[pid] = parent;
            }
        }

        var mine = new HashSet<int> { root };
        for (var added = true; added;)
        {
            added = false;
            foreach (var (pid, parent) in parents)
            {
                if (!mine.Contains(pid) && mine.Contains(parent))
                {
                    added |= mine.Add(pid);
                }
            }
        }

        mine.Remove(root);
        return [.. mine];
    }
}
