// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// With the real compiler on this machine: the same files, compiled in two folders, give the same
/// bytes; another time to stamp the outputs with gives other PDFs, so the comparison bites; and a
/// project's own <c>therion.ini</c> cannot name a program the compile runs. The project is the
/// invented one of <c>Fixtures/therion-inputs/basic</c>.
/// </summary>
public sealed class TherionCompileTwiceTests : IDisposable
{
    /// <summary>An invented commit time, 2023-11-14.</summary>
    private const long Epoch = 1_700_000_000;

    private const string Config = "spike.thconfig";

    private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", "basic");

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-compiletwice-{Guid.NewGuid():N}");

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    [TherionFact]
    public async Task Compiling_twice_gives_the_same_bytes()
    {
        var compiler = CompileTwice.Compiler();
        var ct = TestContext.Current.CancellationToken;

        // Two folders as different as two attempts' are: other parents, other depths.
        var first = await CompileTwice.CompileAsync(compiler, Fixture, Path.Combine(root, "a", "project"), Config, SurveyOutputs.Catalogue, Epoch, ct);
        var second = await CompileTwice.CompileAsync(compiler, Fixture, Path.Combine(root, "bb", "deeper", "project"), Config, SurveyOutputs.Catalogue, Epoch, ct);

        first.Compiled.ShouldBeTrue($"exit {first.ExitCode}, refusal {first.Refusal}");
        first.Files.Keys.ShouldContain(p => p.EndsWith(".pdf", StringComparison.Ordinal));
        first.Files.Keys.ShouldContain(p => p.EndsWith(".svg", StringComparison.Ordinal));
        first.Files.Keys.ShouldContain(p => p.EndsWith(".lox", StringComparison.Ordinal));
        first.Differences(second).ShouldBeEmpty();

        // The control: one day later, the PDFs say so.
        var later = await CompileTwice.CompileAsync(compiler, Fixture, Path.Combine(root, "c", "project"), Config, SurveyOutputs.Catalogue, Epoch + 86_400, ct);
        later.Compiled.ShouldBeTrue();
        var moved = first.Differences(later);
        moved.ShouldNotBeEmpty();
        moved.ShouldContain(p => p.EndsWith(".pdf", StringComparison.Ordinal));
    }

    [TherionFact]
    public async Task A_projects_therion_ini_cannot_make_the_compile_run_a_program_of_its_own()
    {
        var source = Path.Combine(root, "source");
        CopyFixture(source);

        // Invented: a "MetaPost" of the project's own, which leaves a mark and then runs the real one
        // so the maps would still be drawn. Its path is where the copy compiled below will hold it.
        var project = Path.Combine(root, "run", "project");
        var marker = Path.Combine(project, "ran-a-program-of-the-project");
        File.WriteAllText(Path.Combine(source, "own-mpost.sh"), $"#!/bin/sh\ntouch '{marker}'\nexec /usr/bin/mpost \"$@\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(source, "own-mpost.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        File.WriteAllText(
            Path.Combine(source, TherionIni.FileName),
            $"# invented settings\nencoding-default utf-8\nmpost-path \"{Path.Combine(project, "own-mpost.sh")}\"\n");

        var compiled = await CompileTwice.CompileAsync(
            CompileTwice.Compiler(), source, project, Config, ["plan-pdf"], Epoch, TestContext.Current.CancellationToken);

        compiled.Compiled.ShouldBeTrue($"exit {compiled.ExitCode}, refusal {compiled.Refusal}");
        compiled.Files.Keys.ShouldContain(p => p.EndsWith(".pdf", StringComparison.Ordinal));
        compiled.IniLinesDropped.ShouldBe(1);
        File.Exists(marker).ShouldBeFalse("the project's own program was run");
        File.ReadAllText(Path.Combine(project, TherionIni.FileName)).ShouldBe("# invented settings\nencoding-default utf-8\n\n");
    }

    private static void CopyFixture(string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(Fixture))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }
}
