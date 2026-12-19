// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A layout's TeX that inputs a file by a path climbing out of Therion's working folder,
/// <c>../../tex/macros.tex</c>, reaches the project's own file whichever chain confines the
/// compile: Therion works in a folder of its own under the temporary directory, and that directory
/// is the project's scratch folder under bubblewrap as under Landlock, so the same project compiles
/// the same way on this machine and in the compiler service. The project is invented.
/// </summary>
public sealed class LayoutTexInputTests : IDisposable
{
    private const string Marker = "LAYOUT-MACROS-LOADED";

    private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", "basic");

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-layouttex-{Guid.NewGuid():N}");

    public LayoutTexInputTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TherionFact]
    public async Task A_layout_input_climbing_from_therions_working_folder_reaches_the_project_under_bubblewrap()
    {
        var compiler = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal, TimeoutSeconds = 300 }),
            NullLogger<LocalSurveyCompiler>.Instance);
        compiler.Confinement.ShouldNotBeNull().Mechanism.ShouldBe(ConfinementFacts.Bubblewrap);

        await CompilesWithTheProjectsMacrosAsync(compiler);
    }

    [TherionFact]
    public async Task A_layout_input_climbing_from_therions_working_folder_reaches_the_project_under_landlock()
    {
        var compiler = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                TimeoutSeconds = 300,
                BwrapPath = Path.Combine(root, "no-bwrap-here"),
                AllowUnsandboxed = true,
            }),
            NullLogger<LocalSurveyCompiler>.Instance);
        if (compiler.Confinement?.Mechanism != ConfinementFacts.Landlock)
        {
            Assert.Skip("Landlock through setpriv is not usable on this machine.");
        }

        await CompilesWithTheProjectsMacrosAsync(compiler);
    }

    private async Task CompilesWithTheProjectsMacrosAsync(LocalSurveyCompiler compiler)
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var (input, found) in new[] { ("macros.tex", true), ("absent.tex", false) })
        {
            var project = Directory.CreateDirectory(Path.Combine(root, "project-" + Path.GetFileNameWithoutExtension(input))).FullName;
            foreach (var file in Directory.EnumerateFiles(Fixture).Where(f => Path.GetFileName(f) != "spike.thconfig"))
            {
                File.Copy(file, Path.Combine(project, Path.GetFileName(file)));
            }

            Directory.CreateDirectory(Path.Combine(project, "out"));
            Directory.CreateDirectory(Path.Combine(project, "tex"));
            await File.WriteAllTextAsync(Path.Combine(project, "tex", "macros.tex"), "\\immediate\\write16{" + Marker + "}\n", ct);
            await File.WriteAllTextAsync(Path.Combine(project, "up.thconfig"), string.Join('\n',
            [
                "encoding utf-8",
                "source spike.th",
                "layout lay",
                "  scale 1 200",
                "  code tex-map",
                "    \\input ../../tex/" + input,
                "  endcode",
                "endlayout",
                "export map -projection plan -fmt pdf -layout lay -o out/plan.pdf",
                string.Empty,
            ]), ct);

            var result = await compiler.CompileAsync(
                new SurveyCompileRequest(project, "up.thconfig", TimeSpan.FromSeconds(300), 1_700_000_000), new Progress<SurveyCompileProgress>(), ct);

            var said = result.LogText + "\n" + result.OutputTail;
            // The control: the same climb to a file that is not there fails, so the first result is
            // the project's file being found, not TeX passing over a missing input.
            said.Contains(Marker, StringComparison.Ordinal).ShouldBe(found, input);
            result.OutputFiles.Contains("out/plan.pdf").ShouldBe(found, input);
        }
    }
}
