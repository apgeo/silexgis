// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// Without bubblewrap a compile is confined with Landlock through <c>setpriv</c>: the rules are the
/// table of what a compile may reach and nothing more, <c>setpriv</c> is the outermost program so
/// the limits and the compiler run inside it, and — on a machine whose kernel offers Landlock — a
/// program started that way cannot read, write or read through a link into a directory beside its
/// project, while the same program unconfined can. The projects and programs are invented.
/// </summary>
public sealed class CompileConfinementTests : IDisposable
{
    private const long Epoch = 1_700_000_000;

    private const string Config = "proba.thconfig";

    private const string Setpriv = "/usr/bin/setpriv";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-confinement-{Guid.NewGuid():N}");

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    [Fact]
    public void The_rules_are_the_table_and_name_neither_proc_nor_tmp()
    {
        const string Project = "/srv/invented/work/0123/project";

        var rules = CompileConfinement.SetprivRules(Project + "/", "/usr/bin/therion");

        List<string> expected = ["--landlock-access", "fs"];
        // The configuration Therion and TeX read, named one by one: never the whole of /etc, where
        // the accounts and the host's names are. A file gets a file's rights only.
        foreach (var root in new[]
                 {
                     "/usr", "/etc/therion.ini", "/etc/texmf", "/etc/ld.so.cache", "/etc/alternatives", "/etc/fonts", "/var/lib/texmf",
                 }.Where(Path.Exists))
        {
            var rights = File.Exists(root) ? "execute,read-file" : "execute,read-file,read-dir";
            expected.AddRange(["--landlock-rule", $"path-beneath:{rights}:{root}"]);
        }

        expected.AddRange(["--landlock-rule", "path-beneath:read-file,write-file,truncate:/dev/null"]);
        expected.AddRange(
        [
            "--landlock-rule",
            "path-beneath:read-file,read-dir,write-file,truncate,remove-dir,remove-file,make-dir,make-reg,make-sym,make-fifo,make-sock,refer:"
                + Project,
        ]);
        rules.ShouldBe(expected);
        rules.ShouldNotContain(r => r.Contains(":/proc", StringComparison.Ordinal) || r.Contains(":/tmp", StringComparison.Ordinal));
        rules.ShouldNotContain(r => r.Contains("make-char", StringComparison.Ordinal) || r.Contains("make-block", StringComparison.Ordinal));
        rules.ShouldNotContain(r => r.EndsWith(":/etc", StringComparison.Ordinal));
    }

    [Fact]
    public void A_therion_installed_outside_usr_is_readable_at_its_own_place_and_nothing_more()
    {
        var rules = CompileConfinement.SetprivRules("/srv/invented/project", "/opt/invented-therion/bin/therion");

        rules.ShouldContain("path-beneath:execute,read-file,read-dir:/opt/invented-therion/bin");
        rules.Count(r => r.StartsWith("path-beneath:", StringComparison.Ordinal) && r.Contains("write-file", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public void Without_bubblewrap_setpriv_comes_first_then_the_limits_then_the_compiler_with_the_time_in_its_environment()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Landlock is Linux's.");
        }

        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var runner = new SandboxedTherionRunner(
            "/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true }, new Lazy<string?>(Setpriv));
        runner.Confinement.ShouldBe(ConfinementFacts.BySetpriv);

        var start = runner.Wrap(Therion(), project, Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName), TimeSpan.FromMinutes(1), Epoch);
        List<string> command = [start.FileName, .. start.ArgumentList];

        command[0].ShouldBe(Setpriv);
        var end = command.IndexOf("--");
        command[1..end].ShouldBe(CompileConfinement.SetprivRules(project, "/usr/bin/therion"));
        var after = command[(end + 1)..];
        if (ExecutableSearch.OnPath("prlimit") is { } prlimit)
        {
            after[0].ShouldBe(prlimit);
        }

        if (ExecutableSearch.OnPath("timeout") is { } timeout)
        {
            after.ShouldContain(timeout);
            after.IndexOf(timeout).ShouldBeGreaterThan(0);
        }

        after.ShouldNotContain(a => a.EndsWith("bwrap", StringComparison.Ordinal));
        after[^2..].ShouldBe(["/usr/bin/therion", Config]);
        start.Environment["SOURCE_DATE_EPOCH"].ShouldBe("1700000000");
        start.Environment["HOME"].ShouldBe(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName));
    }

    [Fact]
    public void With_bubblewrap_setpriv_is_never_added_since_bubblewrap_cannot_run_under_landlock()
    {
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var runner = new SandboxedTherionRunner("/usr/bin/therion", "/usr/bin/bwrap", new SurveyCompilerOptions(), new Lazy<string?>(Setpriv));

        runner.Confinement.ShouldBe(ConfinementFacts.ByBubblewrap);
        var start = runner.Wrap(Therion(), project, Path.Combine(project, ".tmp"), TimeSpan.FromMinutes(1), Epoch);
        start.FileName.ShouldNotBe(Setpriv);
        start.ArgumentList.ShouldNotContain(Setpriv);
        start.ArgumentList.ShouldNotContain("--landlock-access");
    }

    [Fact]
    public void Facts_that_say_landlock_with_no_setpriv_start_nothing()
    {
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var runner = new SandboxedTherionRunner("/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });

        runner.Confinement.ShouldBe(ConfinementFacts.Unconfined);
        Should.Throw<InvalidOperationException>(() =>
            runner.Wrap(Therion(), project, Path.Combine(project, ".tmp"), TimeSpan.FromMinutes(1), Epoch, ConfinementFacts.BySetpriv));
    }

    [Fact]
    public void A_runs_summary_says_what_confined_it_and_the_limits_it_ran_under()
    {
        var options = new SurveyCompilerOptions { AllowUnsandboxed = true, MaxMemoryBytes = 512L * 1024 * 1024, MaxOutputFileBytes = 2L * 1024 * 1024 };
        var runner = new SandboxedTherionRunner("/usr/bin/therion", bwrapPath: null, options, new Lazy<string?>(Setpriv));

        var summary = runner.Summary(3, TimeSpan.FromMilliseconds(1234), TimeSpan.FromSeconds(100), runner.Confinement);

        summary.Schema.ShouldBe(StepContract.ResourcesSchema);
        summary.Source.ShouldBe(StepResourceSummary.SourceRunner);
        summary.WallMs.ShouldBe(1234);
        summary.ExitCode.ShouldBe(3);
        summary.Confinement.ShouldNotBeNull().Mechanism.ShouldBe(StepConfinement.Landlock);
        summary.Confinement.Abi.ShouldBeNull();
        summary.Confinement.Scopes.ShouldBeEmpty();
        summary.Limits.ShouldNotBeNull().TimeoutSeconds.ShouldBe(100);
        if (ExecutableSearch.OnPath("prlimit") is not null && !OperatingSystem.IsWindows())
        {
            summary.Limits.ShouldBe(new StepResourceLimits(512L * 1024 * 1024, 130, 2L * 1024 * 1024, 100));
        }

        // Nothing the runner cannot measure is made up.
        summary.UserMs.ShouldBeNull();
        summary.MaxRssKiB.ShouldBeNull();
        summary.KilledBy.ShouldBeNull();
        StepContract.ParseResources(StepContract.ToJson(summary)).ShouldNotBeNull().Confinement!.Mechanism.ShouldBe(StepConfinement.Landlock);
    }

    [Fact]
    public void The_probe_answers_no_for_a_program_that_is_missing_or_cannot_apply_a_rule()
    {
        CompileConfinement.SetprivLandlockUsable(Path.Combine(root, "nowhere", "setpriv")).ShouldBeFalse();
        if (!OperatingSystem.IsWindows() && File.Exists("/usr/bin/false"))
        {
            CompileConfinement.SetprivLandlockUsable("/usr/bin/false").ShouldBeFalse();
        }
    }

    [Fact]
    public async Task A_confined_run_cannot_read_write_or_read_through_a_link_into_the_run_beside_it()
    {
        if (!LandlockHere(out var setpriv))
        {
            Assert.Skip("Needs Linux, setpriv and a kernel that offers Landlock.");
        }

        var other = Directory.CreateDirectory(Path.Combine(root, "other", "project")).FullName;
        File.WriteAllText(Path.Combine(other, "secret.th"), "invented\n");
        var project = Directory.CreateDirectory(Path.Combine(root, "run", "project")).FullName;
        File.WriteAllText(Path.Combine(project, Config), "invented\n");

        // A stand-in compiler that tries each way out and writes down what it got.
        var program = Program(
            $"cat '{other}/secret.th' > /dev/null 2>&1 && echo read >> seen || echo no-read >> seen",
            $"touch '{other}/planted' 2>/dev/null && echo write >> seen || echo no-write >> seen",
            $"ln -s '{other}/secret.th' link && (cat link > /dev/null 2>&1 && echo link >> seen || echo no-link >> seen)",
            "mkdir -p own/deeper && echo mine > own/deeper/file && echo own >> seen");

        var confined = new SandboxedTherionRunner(
            program, bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true }, new Lazy<string?>(setpriv));
        var run = await confined.RunAsync(project, Config, TimeSpan.FromSeconds(60), Epoch, _ => { }, TestContext.Current.CancellationToken);

        run.ExitCode.ShouldBe(0);
        File.ReadAllLines(Path.Combine(project, "seen")).ShouldBe(["no-read", "no-write", "no-link", "own"]);
        File.Exists(Path.Combine(other, "planted")).ShouldBeFalse();
        run.Resources.ShouldNotBeNull().Confinement.ShouldNotBeNull().Mechanism.ShouldBe(StepConfinement.Landlock);

        // The control: the same program, unconfined, gets all three.
        var free = Directory.CreateDirectory(Path.Combine(root, "free", "project")).FullName;
        File.WriteAllText(Path.Combine(free, Config), "invented\n");
        var unconfined = new SandboxedTherionRunner(program, bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });
        (await unconfined.RunAsync(free, Config, TimeSpan.FromSeconds(60), Epoch, _ => { }, TestContext.Current.CancellationToken)).ExitCode.ShouldBe(0);
        File.ReadAllLines(Path.Combine(free, "seen")).ShouldBe(["read", "write", "link", "own"]);
    }

    [TherionFact]
    public async Task Under_landlock_the_real_compiler_draws_the_same_bytes_as_under_bubblewrap()
    {
        if (!LandlockHere(out _))
        {
            Assert.Skip("Needs a kernel that offers Landlock and setpriv.");
        }

        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", "basic");
        var ct = TestContext.Current.CancellationToken;
        var landlock = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                BwrapPath = Path.Combine(root, "nowhere", "bwrap"),
                AllowUnsandboxed = true,
            }),
            NullLogger<LocalSurveyCompiler>.Instance);
        landlock.Confinement.ShouldBe(ConfinementFacts.BySetpriv);
        landlock.Confined.ShouldBeFalse();
        landlock.IsolatesCompiles.ShouldBeFalse();
        landlock.Slots.ShouldBe(1);

        var bubblewrap = CompileTwice.Compiler();
        bubblewrap.Confinement.ShouldBe(ConfinementFacts.ByBubblewrap);
        bubblewrap.IsolatesCompiles.ShouldBeTrue();
        bubblewrap.Slots.ShouldBe(LocalSurveyCompiler.IsolatedSlots);

        var confined = await CompileTwice.CompileAsync(landlock, fixture, Path.Combine(root, "l", "project"), "spike.thconfig", SurveyOutputs.Catalogue, Epoch, ct);
        var sandboxed = await CompileTwice.CompileAsync(bubblewrap, fixture, Path.Combine(root, "b", "project"), "spike.thconfig", SurveyOutputs.Catalogue, Epoch, ct);

        confined.Compiled.ShouldBeTrue($"exit {confined.ExitCode}, refusal {confined.Refusal}");
        confined.Files.Keys.ShouldContain(p => p.EndsWith(".pdf", StringComparison.Ordinal));
        confined.Differences(sandboxed).ShouldBeEmpty();
    }

    private static bool LandlockHere(out string setpriv)
    {
        setpriv = OperatingSystem.IsLinux() ? ExecutableSearch.OnPath("setpriv") ?? "" : "";
        return setpriv.Length > 0 && CompileConfinement.SetprivLandlockUsable(setpriv);
    }

    private static System.Diagnostics.ProcessStartInfo Therion()
    {
        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/therion");
        start.ArgumentList.Add(Config);
        return start;
    }

    private string Program(params string[] asCompile)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var program = Path.Combine(directory, "therion");
        File.WriteAllText(program, string.Join('\n', ["#!/bin/sh", .. asCompile, "exit 0", string.Empty]));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return program;
    }
}
