// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A survey compiler for tests: it says it is there, and when asked to compile writes every output
/// the project's configuration names (except those it is told to leave out) with invented content,
/// and a log shaped as Therion writes one, saying so.
/// </summary>
/// <param name="logSaysFailed">Whether the log it writes reports an error, as a survey Therion cannot compile gets.</param>
/// <param name="leaveOut">Output paths, as the configuration names them, it does not write.</param>
internal sealed partial class FakeSurveyCompiler(bool logSaysFailed = false, params string[] leaveOut) : ISurveyCompiler
{
    public const string FakeVersion = "fake-compiler 1.0";

    private int calls;

    public bool IsAvailable => true;

    /// <summary>Whether it says it runs sandboxed; repository builds are refused by a compiler that does not.</summary>
    public bool Confined { get; init; } = true;

    public string? Version => FakeVersion;

    /// <summary>The environment's fingerprint it says it compiles in; none unless given.</summary>
    public string? Environment { get; init; }

    /// <summary>How many lines of a project's therion.ini it says it left out of each compile.</summary>
    public int IniLinesDropped { get; init; }

    /// <summary>The summary of each compile it gives back; none unless given.</summary>
    public SilexGis.Domain.Pipelines.StepResourceSummary? Resources { get; init; }

    /// <summary>Whether it says its compiles cannot reach each other; not unless given.</summary>
    public bool IsolatesCompiles { get; init; }

    /// <summary>Whether it says a launcher starts and measures its compiles; not unless given.</summary>
    public bool MeasuresResources { get; init; }

    /// <summary>What it says confines its compiles; nothing unless given.</summary>
    public ConfinementFacts? Confinement { get; init; }

    /// <summary>How many compiles it says it honours at once.</summary>
    public int Slots { get; init; } = 1;

    /// <summary>Whether it says projects are made in place, in a directory it shares.</summary>
    public bool PathModeInUse { get; init; }

    /// <summary>The last request it was given.</summary>
    public SurveyCompileRequest? LastRequest { get; private set; }

    /// <summary>
    /// The coordinate system its log says the outputs were written in, as Therion names it; null
    /// for a log of a survey fixed to no position, which names none.
    /// </summary>
    public string? OutputCoordinateSystem { get; init; } = "UTM35";

    /// <summary>The word every output it writes starts with, so two compilers' outputs differ.</summary>
    public string Word { get; init; } = "invented";

    /// <summary>
    /// Lines written into the log just before it ends, as Therion writes its survey statistics and
    /// loop errors; null for a log with none.
    /// </summary>
    public string? StatisticsBlock { get; init; }

    /// <summary>
    /// Called once its compile has ended and before it hands back the log, as a compiler of the
    /// service settles each compile; the service's harness gives it the service's own.
    /// </summary>
    public CompileSettling? Settle { get; set; }

    /// <summary>Run while it compiles, with the request, before anything is written.</summary>
    public Action<SurveyCompileRequest>? WhileCompiling { get; init; }

    /// <summary>How many compiles were asked of it.</summary>
    public int Calls => calls;

    /// <summary>Every file of the last project it was given, by its path relative to the project, with its text.</summary>
    public IReadOnlyDictionary<string, string> LastProject { get; private set; } = new Dictionary<string, string>();

    public async Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        LastRequest = request;
        LastProject = Directory.EnumerateFiles(request.ProjectDirectory, "*", SearchOption.AllDirectories)
            .ToDictionary(
                f => Path.GetRelativePath(request.ProjectDirectory, f).Replace('\\', '/'),
                f => File.ReadAllText(f));

        WhileCompiling?.Invoke(request);
        progress.Report(new SurveyCompileProgress("writing the outputs", 75, SilexGis.Domain.Pipelines.StepProgressCodes.CompileWriting));
        var config = await File.ReadAllTextAsync(Path.Combine(request.ProjectDirectory, request.ConfigFileName), ct);
        var log = new StringBuilder("therion 6.3.4 (2025-04-08)\nreading source files ... done\n");
        if (OutputCoordinateSystem is { } cs)
        {
            log.Append("output coordinate system: ").Append(cs).Append('\n');
        }

        var written = new List<string>();
        foreach (Match output in OutputOption().Matches(config))
        {
            var relative = output.Groups["path"].Value;
            if (leaveOut.Contains(relative, StringComparer.Ordinal))
            {
                continue;
            }

            var path = Path.Combine([request.ProjectDirectory, .. relative.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, $"{Word} {relative}", ct);
            log.Append("writing ").Append(relative).Append(" ... done\n");
            written.Add(relative);
        }

        if (logSaysFailed)
        {
            log.Append("error: invented failure -- an invented reason\n");
        }

        if (StatisticsBlock is { } statistics)
        {
            log.Append(statistics.ReplaceLineEndings("\n").TrimEnd('\n')).Append('\n');
        }

        log.Append("compilation time: 1 sec\n");
        await File.WriteAllTextAsync(Path.Combine(request.ProjectDirectory, "therion.log"), log.ToString(), ct);
        if (Settle is { } settle)
        {
            await settle(null, CancellationToken.None);
        }

        return new SurveyCompileResult(!logSaysFailed, logSaysFailed ? 1 : 0, log.ToString(), written, "invented tail", IniLinesDropped, Resources);
    }

    [GeneratedRegex("""-o\s+"(?<path>[^"]+)"|-o\s+(?<path>\S+)""")]
    private static partial Regex OutputOption();
}
