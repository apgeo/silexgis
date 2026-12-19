// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>How one compile of a project ended, and the hash of every file it wrote.</summary>
/// <param name="ExitCode">Therion's exit code; -1 when it was never started.</param>
/// <param name="Refusal">The code the scaffold or the runner refused the project with, or null.</param>
/// <param name="TimedOut">Whether it ran past its deadline.</param>
/// <param name="Files">Every file under the outputs Therion said it wrote, by its path relative to the project, with its SHA-256.</param>
/// <param name="IniLinesDropped">The lines of the project's own therion.ini left out.</param>
internal sealed record CompiledProject(int ExitCode, string? Refusal, bool TimedOut, IReadOnlyDictionary<string, string> Files, int IniLinesDropped)
{
    /// <summary>Whether it compiled and wrote something.</summary>
    public bool Compiled => ExitCode == 0 && Files.Count > 0;

    /// <summary>
    /// Whether a repository build would keep it: compiled, or stopped with an error after writing
    /// the survey's model — Therion writes the model before the drawings, and a build imports it.
    /// </summary>
    public bool Built => Compiled || (ExitCode > 0 && !TimedOut && Files.Keys.Any(IsModel));

    private static bool IsModel(string path) =>
        path.EndsWith(".lox", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".3d", StringComparison.OrdinalIgnoreCase);

    /// <summary>The paths whose bytes differ from <paramref name="other"/>'s, and those only one of the two wrote.</summary>
    public IReadOnlyList<string> Differences(CompiledProject other) =>
        [.. Files.Keys.Union(other.Files.Keys, StringComparer.Ordinal)
            .Where(p => !Files.TryGetValue(p, out var a) || !other.Files.TryGetValue(p, out var b) || a != b)
            .Order(StringComparer.Ordinal)];
}

/// <summary>
/// Compiles a project the way a repository build does — a copy of its files, the pipeline's own
/// configuration written around the repository's, the installation's compiler on this machine —
/// so that two compiles of one project can be compared byte for byte.
/// </summary>
internal static class CompileTwice
{
    /// <summary>The compiler of this machine, sandboxed.</summary>
    public static LocalSurveyCompiler Compiler() =>
        new(Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal }), NullLogger<LocalSurveyCompiler>.Instance);

    /// <summary>The installation's ordinary compile timeout.</summary>
    public static TimeSpan Timeout => new SurveyCompilerOptions().Timeout;

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="project"/> as a commit's snapshot is
    /// unpacked — ordinary files and folders, no link, nothing of a top-level scratch folder —
    /// writes the build's configuration around <paramref name="thconfig"/> asking for
    /// <paramref name="outputs"/>, and compiles it stamped with <paramref name="epoch"/>.
    /// </summary>
    public static async Task<CompiledProject> CompileAsync(
        LocalSurveyCompiler compiler, string source, string project, string thconfig, IReadOnlyList<string> outputs, long epoch, CancellationToken ct)
    {
        Copy(source, project);
        SurveyScaffold scaffold;
        try
        {
            scaffold = RepositoryScaffold.Write(project, thconfig, outputs, 500, scaleGiven: false, out _);
        }
        catch (SurveyPipelineException e)
        {
            return new CompiledProject(-1, e.Code, false, new Dictionary<string, string>(), 0);
        }

        SurveyCompileResult result;
        try
        {
            result = await compiler.CompileAsync(
                new SurveyCompileRequest(project, scaffold.ConfigFileName, Timeout, epoch), new Progress<SurveyCompileProgress>(), ct);
        }
        catch (TimeoutException)
        {
            return new CompiledProject(124, null, true, new Dictionary<string, string>(), 0);
        }
        catch (SurveyPipelineException e)
        {
            return new CompiledProject(-1, e.Code, false, new Dictionary<string, string>(), 0);
        }

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var output in result.OutputFiles)
        {
            var full = Path.Combine([project, .. output.Split('/')]);
            var found = Directory.Exists(full)
                ? Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
                : File.Exists(full) ? [full] : [];
            foreach (var file in found.Where(f => !UntrustedFiles.IsLink(f)))
            {
                await using var stream = File.OpenRead(file);
                files[Path.GetRelativePath(project, file).Replace('\\', '/')] = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            }
        }

        return new CompiledProject(result.ExitCode, null, false, files, result.IniLinesDropped);
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        var pending = new Stack<(string From, string To, bool Top)>([(source, target, true)]);
        while (pending.TryPop(out var at))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(at.From))
            {
                var name = Path.GetFileName(entry);
                if (UntrustedFiles.IsLink(entry)
                    || (at.Top && string.Equals(name, SandboxedTherionRunner.ScratchDirectoryName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var to = Path.Combine(at.To, name);
                if (Directory.Exists(entry))
                {
                    Directory.CreateDirectory(to);
                    pending.Push((entry, to, false));
                }
                else
                {
                    File.Copy(entry, to);
                }
            }
        }
    }
}
