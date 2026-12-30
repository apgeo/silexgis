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
/// <remarks>
/// It follows the configuration's <c>input</c> lines, as Therion does, and writes the exports of
/// each file it reaches that are not comments, each relative to the folder of the file that gives
/// it — where Therion writes a relative output — logging it by its path from the project's root.
/// </remarks>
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
    /// The bytes of the Therion model it writes, for a test that has one read; null for invented
    /// words no reader takes for a model.
    /// </summary>
    public byte[]? Model { get; init; }

    /// <summary>
    /// Lines written into the log just before it ends, as Therion writes its survey statistics and
    /// loop errors; null for a log with none.
    /// </summary>
    public string? StatisticsBlock { get; set; }

    /// <summary>
    /// Called once its compile has ended and before it hands back the log, as a compiler of the
    /// service settles each compile; the service's harness gives it the service's own.
    /// </summary>
    public CompileSettling? Settle { get; set; }

    /// <summary>
    /// The smallest scale, as 1 to this, at which its maps fit a page; null when they always fit.
    /// A configuration that draws at a larger scale — a smaller number — gets every drawing left out,
    /// the model written, and Therion's own words that the map is too large for a PDF page, as a
    /// cave too long for its page does.
    /// </summary>
    public int? MapsFitFrom { get; init; }

    /// <summary>The largest scale its log says a map too large fits at, as 1 to this; null when it does not say.</summary>
    public int? SaysMaximalScale { get; set; }

    /// <summary>Says which outputs, by their path as the configuration names them, it does not write; none unless given.</summary>
    public Func<string, bool>? LeavesOut { get; set; }

    /// <summary>
    /// The files it writes for an export into a shapefile, by name: Therion makes a folder of the
    /// export's name (ending in ".shp", or in "-shp" for the catalogue's own) and one shapefile in it for each kind of thing drawn.
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Shapefiles { get; init; } =
        new[] { "outline2d.shp", "outline2d.shx", "outline2d.dbf", "outline2d.prj" }.ToDictionary(n => n, n => Encoding.UTF8.GetBytes("invented " + n));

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

        var tooLarge = MapsFitFrom is { } fits
            && LayoutScale().Match(config) is { Success: true } drawn
            && int.Parse(drawn.Groups["scale"].Value, System.Globalization.CultureInfo.InvariantCulture) < fits;
        var failed = logSaysFailed || tooLarge;
        var written = new List<string>();
        var asked = OutputOption().Matches(config).Select(m => m.Groups["path"].Value)
            .Concat(InputsExports(request.ProjectDirectory, config, "", depth: 0))
            .ToList();
        foreach (var relative in asked)
        {
            if (leaveOut.Contains(relative, StringComparer.Ordinal)
                || LeavesOut?.Invoke(relative) == true
                || (tooLarge && relative.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var path = Path.Combine([request.ProjectDirectory, .. relative.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (relative.EndsWith(".shp", StringComparison.OrdinalIgnoreCase) || relative.EndsWith("-shp", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(path);
                foreach (var (name, bytes) in Shapefiles)
                {
                    await File.WriteAllBytesAsync(Path.Combine(path, name), bytes, ct);
                }
            }
            else if (Model is { } model && relative.EndsWith(".lox", StringComparison.Ordinal))
            {
                await File.WriteAllBytesAsync(path, model, ct);
            }
            else
            {
                await File.WriteAllTextAsync(path, $"{Word} {relative}", ct);
            }

            log.Append("writing ").Append(relative).Append(" ... done\n");
            written.Add(relative);
        }

        if (logSaysFailed)
        {
            log.Append("error: invented failure -- an invented reason\n");
        }

        if (tooLarge)
        {
            log.Append(SaysMaximalScale is { } maximal
                ? $"therion: error -- scale too large -- maximal scale for this configuration is 1 : {maximal}\n"
                : "making map ... therion: error -- Map is too large for PDF format. Try smaller scale!\n");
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

        return new SurveyCompileResult(!failed, failed ? 1 : 0, log.ToString(), written, "invented tail", IniLinesDropped, Resources);
    }

    /// <summary>
    /// The outputs the exports of the files <paramref name="text"/> inputs ask for, each by its path
    /// from the project's root: a file's relative <c>-o</c> is taken from that file's folder.
    /// </summary>
    private static IEnumerable<string> InputsExports(string project, string text, string folder, int depth)
    {
        if (depth > 4)
        {
            yield break;
        }

        foreach (var line in text.Split('\n'))
        {
            if (InputLine().Match(line) is not { Success: true } input)
            {
                continue;
            }

            var named = input.Groups["path"].Value;
            var relative = folder.Length == 0 ? named : folder + "/" + named;
            var path = Path.Combine([project, .. relative.Split('/')]);
            if (!File.Exists(path))
            {
                continue;
            }

            var inner = File.ReadAllText(path);
            var innerFolder = relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
            foreach (var exportLine in inner.Split('\n').Where(l => !l.TrimStart().StartsWith('#') && l.TrimStart().StartsWith("export", StringComparison.Ordinal)))
            {
                foreach (Match output in OutputOption().Matches(exportLine))
                {
                    var written = output.Groups["path"].Value;
                    yield return innerFolder.Length == 0 ? written : innerFolder + "/" + written;
                }
            }

            foreach (var deeper in InputsExports(project, inner, innerFolder, depth + 1))
            {
                yield return deeper;
            }
        }
    }

    [GeneratedRegex("""-o\s+"(?<path>[^"]+)"|-o\s+(?<path>\S+)""")]
    private static partial Regex OutputOption();

    [GeneratedRegex("""^\s*input\s+"?(?<path>[^"\s]+)"?\s*$""")]
    private static partial Regex InputLine();

    [GeneratedRegex("""^\s*scale\s+1\s+(?<scale>[0-9]+)\s*$""", RegexOptions.Multiline)]
    private static partial Regex LayoutScale();
}
