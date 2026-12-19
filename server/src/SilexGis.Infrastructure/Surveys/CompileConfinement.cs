// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>What confines a compile on this machine.</summary>
/// <param name="Mechanism"><see cref="Landlock"/>, <see cref="Bubblewrap"/> or <see cref="None"/>.</param>
/// <param name="LandlockAbi">The Landlock version the kernel offers, where it is known; <c>setpriv</c> does not say it.</param>
/// <param name="Scopes">What Landlock fences besides files (signals, abstract sockets, TCP); none under <c>setpriv</c>.</param>
public sealed record ConfinementFacts(string Mechanism, int? LandlockAbi, IReadOnlyList<string> Scopes)
{
    public const string Landlock = StepConfinement.Landlock;

    public const string Bubblewrap = StepConfinement.Bubblewrap;

    public const string None = StepConfinement.None;

    /// <summary>bubblewrap: a filesystem, network, process and user namespace of the compile's own.</summary>
    public static ConfinementFacts ByBubblewrap { get; } = new(Bubblewrap, null, []);

    /// <summary>Landlock applied by <c>setpriv</c>: files only, at a version it does not report.</summary>
    public static ConfinementFacts BySetpriv { get; } = new(Landlock, null, []);

    /// <summary>Landlock applied by the compile launcher, at the version its probe gave, with what that version fences besides files.</summary>
    public static ConfinementFacts ByLauncher(LauncherProbe probe) => new(Landlock, probe.LandlockAbi, probe.Scopes);

    /// <summary>Nothing but the limits and the emptied environment.</summary>
    public static ConfinementFacts Unconfined { get; } = new(None, null, []);

    /// <summary>The same facts as a step's resource summary carries them.</summary>
    public StepConfinement ToSummary() => new(Mechanism, LandlockAbi, Scopes);
}

/// <summary>
/// Landlock confinement of a compile through util-linux's <c>setpriv</c>, where bubblewrap cannot
/// run: in the compiler service's container, whose default security profile refuses the namespaces
/// bubblewrap is built from, and in local mode on a machine without bubblewrap.
/// </summary>
/// <remarks>
/// <para>
/// A Landlock ruleset is laid on the compile's first process before it starts Therion and is
/// inherited by everything Therion starts — MetaPost, pdfTeX, cavern, a shell — and none of them can
/// lift it. It handles every filesystem right <c>setpriv</c> knows, so whatever no rule grants is
/// refused: a compile can read and run the system's programs, write <c>/dev/null</c>, and do
/// anything inside its own project, and nothing else. In particular it cannot open another run's
/// directory beside its own, for reading or for writing, nor read a file of another run through a
/// link it makes in its own project: Landlock judges the place a path leads to, not the name it was
/// reached by. <c>setpriv</c> also sets "no new privileges", which Landlock requires of a process
/// without capabilities, and which keeps a program with the set-user-id bit from running with
/// other rights.
/// </para>
/// <para>
/// What it does not do: it does not fence signals or sockets, so a compile could still signal
/// another compile of the same account running beside it; and it does not take the network away
/// or hide other processes. So compiles confined this way are not kept apart from each other, and
/// the compiler service runs one at a time with them.
/// </para>
/// <para>
/// No rule names <c>/proc</c> or <c>/tmp</c>: Therion and the TeX programs need neither (their
/// temporary files and their home are a scratch folder inside the project), and without the first a
/// compile cannot read the command lines of other processes either. <c>/var/lib/texmf</c> is
/// needed: MetaPost reads its generated formats there. Linking inside the project stays allowed —
/// TeX makes links in its own tree — because the trusted side never reads through a link the
/// compile left.
/// </para>
/// <para>
/// bubblewrap is not combined with this: under a Landlock domain bubblewrap cannot change mount
/// propagation and fails, so where bubblewrap runs it confines alone.
/// </para>
/// </remarks>
public static class CompileConfinement
{
    /// <summary>The program's name, looked for on the search path.</summary>
    public const string SetprivProgram = "setpriv";

    /// <summary>The rights on the system's programs and configuration directories.</summary>
    public const string ReadOnlyRights = "execute,read-file,read-dir";

    /// <summary>The rights on a single configuration file: a file takes no directory right.</summary>
    public const string ReadOnlyFileRights = "execute,read-file";

    /// <summary>The rights on <c>/dev/null</c>, a single file.</summary>
    public const string NullDeviceRights = "read-file,write-file,truncate";

    /// <summary>
    /// The rights inside the project: every file right but making device files and running a file.
    /// Therion, TeX and MetaPost run only the system's programs; a program a repository ships is
    /// not started from the project.
    /// </summary>
    public const string ProjectRights =
        "read-file,read-dir,write-file,truncate,remove-dir,remove-file,make-dir,make-reg,make-sym,make-fifo,make-sock,refer";

    /// <summary>
    /// Read-only, each when it exists: the programs and libraries, TeX's generated files, and of
    /// <c>/etc</c> only what Therion and the TeX programs read — the same entries bubblewrap binds —
    /// so that a survey that names a file of the machine's own settings cannot read it into its log.
    /// </summary>
    public static IReadOnlyList<string> ReadOnlyRoots { get; } =
        ["/usr", "/etc/therion.ini", "/etc/texmf", "/etc/ld.so.cache", "/etc/alternatives", "/etc/fonts", "/var/lib/texmf"];

    private const string NullDevice = "/dev/null";

    /// <summary>
    /// Whether <c>setpriv</c> at <paramref name="setprivPath"/> can confine a process with Landlock
    /// on this machine: runs it once over <c>/usr/bin/true</c> with a rule for <c>/usr</c>, five
    /// seconds at most, and answers whether that exited 0. False for an older <c>setpriv</c> without
    /// Landlock, a kernel without it, or a security profile that refuses it.
    /// </summary>
    public static bool SetprivLandlockUsable(string setprivPath)
    {
        try
        {
            var start = new ProcessStartInfo(setprivPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in (string[])
                     ["--landlock-access", "fs", "--landlock-rule", $"path-beneath:{ReadOnlyRights}:/usr", "--", "/usr/bin/true"])
            {
                start.ArgumentList.Add(argument);
            }

            SandboxedTherionRunner.ScrubEnvironment(start);

            using var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            process.StandardInput.Close();
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }

            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>setpriv</c> arguments that confine a compile to <paramref name="project"/>, before the
    /// <c>--</c> that ends them: the access type, then one rule per row — the system's directories
    /// that exist, Therion's own directory when it is not under <c>/usr</c>, <c>/dev/null</c>, and
    /// the project.
    /// </summary>
    public static IReadOnlyList<string> SetprivRules(string project, string therionPath)
    {
        var arguments = new List<string> { "--landlock-access", "fs" };
        foreach (var root in ReadOnlyRoots)
        {
            if (Directory.Exists(root))
            {
                arguments.AddRange(Rule(ReadOnlyRights, root));
            }
            else if (File.Exists(root))
            {
                arguments.AddRange(Rule(ReadOnlyFileRights, root));
            }
        }

        // A Therion installed somewhere else than under /usr is readable at its own place.
        var therionDirectory = Path.GetDirectoryName(Path.GetFullPath(therionPath))!;
        if (!therionDirectory.StartsWith("/usr/", StringComparison.Ordinal))
        {
            arguments.AddRange(Rule(ReadOnlyRights, therionDirectory));
        }

        arguments.AddRange(Rule(NullDeviceRights, NullDevice));
        arguments.AddRange(Rule(ProjectRights, Path.TrimEndingDirectorySeparator(Path.GetFullPath(project))));
        return arguments;
    }

    // setpriv reads "path-beneath:<rights>:<path>" up to the second colon and takes the rest as the
    // path, so a path holding a colon is still one path.
    private static string[] Rule(string rights, string path) => ["--landlock-rule", $"path-beneath:{rights}:{path}"];
}
