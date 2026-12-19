// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// What one compile of a tree wrote: each new file by its path under the tree, with its hash; null
/// when it wrote nothing. <paramref name="Clean"/> is whether Therion ended without an error — a
/// compile that stopped after writing the model is kept by a build, so it is compared too.
/// </summary>
internal sealed record ProofOutputs(IReadOnlyDictionary<string, string>? Files, string Log, bool Clean = false)
{
    public bool Compiled => Files is { Count: > 0 };

    public bool SameAs(ProofOutputs other) =>
        Clean == other.Clean && Files is { } mine && other.Files is { } theirs
        && mine.Count == theirs.Count
        && mine.All(f => theirs.TryGetValue(f.Key, out var sha) && sha == f.Value);

    /// <summary>The paths written by one side only, or with other bytes — names only.</summary>
    public IEnumerable<string> Differences(ProofOutputs other) =>
        (Files ?? new Dictionary<string, string>()).Keys.Union((other.Files ?? new Dictionary<string, string>()).Keys)
            .Where(p => Files?.GetValueOrDefault(p) != other.Files?.GetValueOrDefault(p))
            .Order(StringComparer.Ordinal);
}

/// <summary>
/// Compiles a tree with the real Therion for the proof that the reader's list is what a compile
/// reads: the same files, in a directory of the same name, with the outputs' dates fixed, so that
/// two compiles of equal inputs write equal bytes and any difference is a file the list missed.
/// </summary>
/// <remarks>
/// Therion is started directly, outside the pipeline's sandbox, because the comparison needs the
/// fixed date that sandbox does not yet pass on; the configuration it is given is the pipeline's own,
/// written by <see cref="RepositoryScaffold"/>. The scratch folder is the project's own
/// <c>.tmp</c>, as the unsandboxed compile has it, so TeX started from a layout's code block runs
/// two levels under the project, where a repository's <c>../../</c> paths point.
/// </remarks>
internal static class ProofCompile
{
    /// <summary>The fixed date the outputs carry: 2001-01-01, as a Unix time.</summary>
    public const string Epoch = "978307200";

    public static void Place(string project, IEnumerable<SnapshotEntry> entries)
    {
        foreach (var entry in entries.Where(e => e.Bytes is not null))
        {
            var full = Path.Combine([project, .. entry.Name.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, entry.Bytes!);
        }
    }

    /// <summary>The pipeline's own build of <paramref name="project"/>: its scaffold, with <paramref name="outputs"/>.</summary>
    public static Task<ProofOutputs> BuildAsync(string project, string thconfig, IReadOnlyList<string> outputs, TimeSpan timeout)
    {
        try
        {
            RepositoryScaffold.Write(project, thconfig, outputs, 500, scaleGiven: false, out _);
        }
        catch (SurveyPipelineException e)
        {
            return Task.FromResult(new ProofOutputs(null, e.Code));
        }

        return RunAsync(project, RepositoryScaffold.ConfigFileName, timeout);
    }

    /// <summary>The repository's own configuration, compiled as its authors compile it, with its own exports.</summary>
    public static Task<ProofOutputs> OwnAsync(string project, string thconfig, TimeSpan timeout) => RunAsync(project, thconfig, timeout);

    private static async Task<ProofOutputs> RunAsync(string project, string config, TimeSpan timeout)
    {
        var before = Files(project).ToHashSet(StringComparer.Ordinal);
        var scratch = Directory.CreateDirectory(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName)).FullName;
        var start = new ProcessStartInfo("therion")
        {
            WorkingDirectory = project,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(config);
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        start.Environment["HOME"] = scratch;
        start.Environment["TMPDIR"] = scratch;
        start.Environment["TEXMFVAR"] = Path.Combine(scratch, "texmf-var");
        start.Environment["LANG"] = "C.UTF-8";
        start.Environment["SOURCE_DATE_EPOCH"] = Epoch;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            return new ProofOutputs(null, "timeout");
        }

        var log = await output + await error;

        // The log names the run's own folder and its duration, so it is not an output that can be compared.
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Files(project).Where(p => !before.Contains(p) && p != "therion.log"))
        {
            await using var stream = File.OpenRead(Path.Combine([project, .. path.Split('/')]));
            written[path] = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
        }

        return new ProofOutputs(written.Count > 0 ? written : null, log, process.ExitCode == 0);
    }

    private static IEnumerable<string> Files(string project) =>
        Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(project, f).Replace('\\', '/'))
            .Where(p => !p.StartsWith(SandboxedTherionRunner.ScratchDirectoryName + "/", StringComparison.Ordinal)
                && !new FileInfo(Path.Combine(project, p)).Attributes.HasFlag(FileAttributes.ReparsePoint));

    /// <summary>Removes a tree this proof made.</summary>
    public static void Delete(string root) => UntrustedFiles.DeleteTree(root);
}
