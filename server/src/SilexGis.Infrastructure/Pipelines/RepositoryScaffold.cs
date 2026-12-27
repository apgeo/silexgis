// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;
using Therion.Workspace.Import;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Turns an unpacked repository into a project the survey compiler can build with the outputs a
/// build takes, around the repository's own Therion configuration.
/// </summary>
/// <remarks>
/// <para>
/// Two files are written. Beside the repository's configuration, a copy of it with its own
/// <c>export</c> commands turned into comments (see <see cref="TherionConfigText"/>); it sits in the
/// same directory so the sources it names are found where the repository's own build finds them,
/// Therion resolving a source from the directory of the file that names it. At the repository's
/// root, a configuration of the build's own that gives the build's exports, the model first, with a
/// layout of its own for the drawings, and then inputs that copy; the compiler is handed this one,
/// because a compile is started at the root of what it is given. Therion reads every configuration
/// whole before it writes anything and then writes the exports in the order they were given, up to
/// the first that fails: with the build's own first, an export of the project's that fails costs
/// none of what was asked for.
/// </para>
/// <para>
/// The exports and the paths they write are planned by the same library an upload's are, so
/// what the store stage expects is what the configuration asks for. The configuration the build
/// gives is the library's, with its one <c>source</c> line taken out and the <c>input</c> of the copy
/// added at the end.
/// </para>
/// <para>
/// A configuration that gives a <c>system</c> command is refused, as is any file it inputs that
/// gives one. Files the repository's configuration inputs keep their own exports: they are read
/// as written.
/// </para>
/// <para>
/// A build that keeps the configuration's own exports copies it byte for byte instead. The copy
/// still sits beside the original, and that is what keeps its exports writing where the
/// repository's own build writes them: Therion resolves an export's relative <c>-o</c> from the
/// directory of the configuration that gives it, not from where the compile was started.
/// </para>
/// <para>
/// Therion makes no folder for what it writes, and a repository holds no empty one, so the folders
/// the project's kept exports write into are made here when they are missing — inside the project
/// only: an absolute path, one that climbs out of it, or one that leads over a link or a file is
/// left alone, and Therion then says of it what it says anywhere.
/// </para>
/// </remarks>
/// <summary>The two configurations a build writes, as <see cref="RepositoryScaffold.Preview"/> makes them without writing them.</summary>
/// <param name="Thconfig">The repository's configuration, as a path of the repository in normal form.</param>
/// <param name="SourceBytes">The repository's configuration as it is in the commit.</param>
/// <param name="BuildConfig">The build's own configuration, written at the root as <see cref="RepositoryScaffold.ConfigFileName"/>.</param>
/// <param name="SourceCopy">The copy of the repository's configuration, written beside it.</param>
/// <param name="CopyRelative">Where the copy is written, relative to the root.</param>
/// <param name="DrawnAt">The scale the maps are drawn at, as 1 to this.</param>
/// <param name="ExpectedOutputs">What the build expects the compiler to write.</param>
public sealed record ScaffoldPreview(
    string Thconfig,
    byte[] SourceBytes,
    byte[] BuildConfig,
    byte[] SourceCopy,
    string CopyRelative,
    int DrawnAt,
    IReadOnlyList<SurveyExpectedOutput> ExpectedOutputs);

public static class RepositoryScaffold
{
    /// <summary>The build's own configuration, at the repository's root.</summary>
    public const string ConfigFileName = "silexgis-build.thconfig";

    /// <summary>The copy of the repository's configuration, beside it.</summary>
    public const string CopyFileName = "silexgis-source.thconfig";

    /// <summary>The folder the build's outputs are written to.</summary>
    public const string OutputDirectory = "silexgis-out";

    private const string ProjectName = "silexgis";

    private const int MaxInputDepth = 8;

    /// <summary>The most folders made for the project's own exports.</summary>
    private const int MaxExportFolders = 1000;

    /// <summary>Names at the root the compile keeps for itself: a folder made there would stop it.</summary>
    private static readonly string[] CompilesOwnNames =
        [SandboxedTherionRunner.ScratchDirectoryName, SandboxedTherionRunner.LogFileName, TherionIni.FileName];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Writes the build's configuration into <paramref name="projectDirectory"/>, which holds the
    /// unpacked repository. Throws <see cref="SurveyPipelineException"/> when the repository
    /// cannot be built as it stands.
    /// </summary>
    public static SurveyScaffold Write(string projectDirectory, string thconfig, IReadOnlyList<string> outputs, int scale) =>
        Write(projectDirectory, thconfig, outputs, scale, scaleGiven: true, out _);

    /// <summary>
    /// Writes the build's configuration as <see cref="Write(string, string, IReadOnlyList{string}, int)"/>
    /// does, drawing the maps at <paramref name="scale"/> when the build gives one, and otherwise at
    /// the scale of the repository's own layout when its configuration has one — a project drawn at
    /// 1:5000 is one too long to draw at the installation's default — else at <paramref name="scale"/>.
    /// </summary>
    /// <param name="scaleGiven">Whether <paramref name="scale"/> was given for this build rather than being the installation's default.</param>
    /// <param name="drawnAt">The scale the maps are drawn at, as 1 to this.</param>
    public static SurveyScaffold Write(
        string projectDirectory, string thconfig, IReadOnlyList<string> outputs, int scale, bool scaleGiven, out int drawnAt) =>
        Write(projectDirectory, thconfig, outputs, scale, scaleGiven, ownExports: false, out drawnAt);

    /// <summary>
    /// Writes the build's configuration as <see cref="Write(string, string, IReadOnlyList{string}, int, bool, out int)"/>
    /// does, keeping the configuration's own <c>export</c> commands when <paramref name="ownExports"/> is set.
    /// </summary>
    public static SurveyScaffold Write(
        string projectDirectory, string thconfig, IReadOnlyList<string> outputs, int scale, bool scaleGiven, bool ownExports, out int drawnAt)
    {
        var root = Path.GetFullPath(projectDirectory);
        var preview = Preview(root, thconfig, outputs, scale, scaleGiven, ownExports);
        var visited = new HashSet<string>(StringComparer.Ordinal) { preview.Thconfig };
        RefuseCommands(root, preview.Thconfig, Utf8.GetString(preview.SourceBytes), depth: 0, visited);

        ClearTheBuildsNames(root, preview.CopyRelative);
        File.WriteAllBytes(Under(root, preview.CopyRelative), preview.SourceCopy);
        File.WriteAllBytes(Path.Combine(root, ConfigFileName), preview.BuildConfig);
        Directory.CreateDirectory(Path.Combine(root, OutputDirectory));

        // The repository's configuration has its exports only when the build keeps them; what it
        // inputs is read as written either way.
        MakeExportFolders(root, visited.Where(f => ownExports || f != preview.Thconfig));

        drawnAt = preview.DrawnAt;
        return new SurveyScaffold(
            ConfigFileName,
            preview.ExpectedOutputs,
            [],
            Georeferenced: false,
            [ConfigFileName, preview.CopyRelative]);
    }

    /// <summary>
    /// The two configurations <see cref="Write(string, string, IReadOnlyList{string}, int, bool, out int)"/>
    /// would write into the repository at <paramref name="projectDirectory"/>, as bytes, without
    /// writing anything. Throws <see cref="SurveyPipelineException"/> when the configuration is not
    /// a file of the repository; a command a build refuses is the writing's to refuse, not this.
    /// </summary>
    /// <remarks>
    /// Every argument but the directory is one of a build's settings, so what a build writes depends
    /// on the repository's configuration and on those settings and on nothing else.
    /// </remarks>
    public static ScaffoldPreview Preview(string projectDirectory, string thconfig, IReadOnlyList<string> outputs, int scale, bool scaleGiven) =>
        Preview(projectDirectory, thconfig, outputs, scale, scaleGiven, ownExports: false);

    /// <summary>
    /// The two configurations as <see cref="Preview(string, string, IReadOnlyList{string}, int, bool)"/>
    /// makes them, the copy keeping the configuration's own exports when <paramref name="ownExports"/> is set.
    /// </summary>
    public static ScaffoldPreview Preview(
        string projectDirectory, string thconfig, IReadOnlyList<string> outputs, int scale, bool scaleGiven, bool ownExports)
    {
        var root = Path.GetFullPath(projectDirectory);
        var relative = PipelineDefinition.RelativePath(thconfig)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.SourceInvalid, "The Therion configuration is not a path inside the repository.");
        var configPath = Under(root, relative);
        if (!File.Exists(configPath))
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.SourceMissing, $"The repository has no Therion configuration at '{relative}'.");
        }

        var bytes = File.ReadAllBytes(configPath);

        // The copy is made byte for byte: a configuration may be in any encoding Therion reads
        // (its own `encoding` line says which), and Therion's commands are ASCII. Read as Latin-1,
        // every byte is one character and back again, so only the lines turned into comments change.
        var bytewise = Encoding.Latin1.GetString(bytes);
        var directory = relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
        var copyRelative = directory.Length == 0 ? CopyFileName : directory + "/" + CopyFileName;
        var copy = ownExports ? bytes : Encoding.Latin1.GetBytes(TherionConfigText.WithoutExports(bytewise));

        var drawnAt = scaleGiven ? scale : TherionConfigText.LayoutScale(bytewise) ?? scale;
        var (options, names) = Options(outputs, drawnAt);
        var planned = TopodroidProjectScaffold.BuildThconfig(options);
        var sourceLine = $"source {ProjectName}.th\n";
        var at = planned.IndexOf(sourceLine, StringComparison.Ordinal);
        if (at < 0 || planned.IndexOf(sourceLine, at + 1, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException("The planned configuration does not name its source once.");
        }

        // Therion gives a map the language set above its export, and the build's exports stand above
        // the repository's configuration: the language it sets is said before them.
        var language = TherionConfigText.Language(bytewise) is { } said ? $"language {said}\n" : "";
        var config = planned.Remove(at, sourceLine.Length).Insert(at, language).TrimEnd('\n')
            + $"\n\n# the repository's configuration\ninput \"{copyRelative}\"\n";
        var expected = TopodroidProjectScaffold.ExpectedOutputs(options);
        return new ScaffoldPreview(
            relative,
            bytes,
            Utf8.GetBytes(config),
            copy,
            copyRelative,
            drawnAt,
            [.. expected.Select((e, i) => new SurveyExpectedOutput(names[i], e.RelativePath))]);
    }

    /// <summary>
    /// What a build asking for <paramref name="outputs"/> expects the compiler to write, each under
    /// its catalogue name, in the order the configuration asks for them — the same list
    /// <see cref="Write"/> answers, without writing anything.
    /// </summary>
    public static IReadOnlyList<SurveyExpectedOutput> ExpectedOutputs(IReadOnlyList<string> outputs, int scale)
    {
        var (options, names) = Options(outputs, scale);
        return [.. TopodroidProjectScaffold.ExpectedOutputs(options).Select((e, i) => new SurveyExpectedOutput(names[i], e.RelativePath))];
    }

    private static (ScaffoldOptions Options, List<string> Names) Options(IReadOnlyList<string> outputs, int scale)
    {
        var exports = new List<ExportItem>();
        var names = new List<string>();
        foreach (var name in outputs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ScaffoldExportPresets.Catalogue.TryGetValue(name, out var items))
            {
                exports.AddRange(items);
                names.AddRange(items.Select(_ => name));
            }
        }

        return (new ScaffoldOptions
        {
            ProjectName = ProjectName,
            OutputDir = OutputDirectory,
            Scale = scale,
            Exports = exports,
        }, names);
    }

    /// <summary>
    /// Makes room for what the build writes into the repository: the names it writes its own files
    /// under must not be folders, the outputs folder must be a folder if it is there, and a log the
    /// repository holds at its root is removed — the compiler writes its own there, and one left
    /// committed would be read as this compile's, or stop a compile service's answer from being
    /// unpacked over it.
    /// </summary>
    private static void ClearTheBuildsNames(string root, string copyRelative)
    {
        var outputs = Path.Combine(root, OutputDirectory);
        if (UntrustedFiles.EntryExists(outputs) && (UntrustedFiles.IsLink(outputs) || !Directory.Exists(outputs)))
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.SourceInvalid,
                $"The repository has a file named '{OutputDirectory}' at its root, where a build writes its outputs. Rename it to build here.");
        }

        foreach (var name in new[] { ConfigFileName, copyRelative, SandboxedTherionRunner.LogFileName })
        {
            var path = Under(root, name);
            if (Directory.Exists(path) && !UntrustedFiles.IsLink(path))
            {
                throw new SurveyPipelineException(
                    SurveyPipelineFailures.SourceInvalid,
                    $"The repository has a folder named '{name}', where a build writes a file of its own. Rename it to build here.");
            }
        }

        var log = Path.Combine(root, SandboxedTherionRunner.LogFileName);
        if (UntrustedFiles.EntryExists(log))
        {
            File.Delete(log);
        }
    }

    /// <summary>
    /// Refuses the configuration when it, or any file it inputs, gives a command a build does not
    /// run. Fails closed: an input that cannot be followed inside the repository — an absolute
    /// path, one that leaves it, one that is not there, or one past the depth Therion would reach
    /// in a sane project — is refused too, because what it names cannot be checked.
    /// </summary>
    private static void RefuseCommands(string root, string relative, string text, int depth, HashSet<string> visited)
    {
        if (TherionConfigText.Refusals(text) is [var first, ..])
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.ConfigRefused,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{relative}, line {first.Line}: '{first.Command}' runs a program on the server, which a build does not do. Remove the line to build here."));
        }

        var directory = relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
        foreach (var input in TherionConfigText.Inputs(text))
        {
            // Beside the file that names it, as Therion looks first; else from the repository's root.
            var found = new[] { Resolved(directory, input), Resolved("", input) }
                .OfType<string>()
                .Where(candidate => File.Exists(Under(root, candidate)))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (found.Count == 0)
            {
                throw new SurveyPipelineException(
                    SurveyPipelineFailures.ConfigRefused,
                    $"{relative}: the input '{input}' is not a file inside the repository, so a build cannot check what it holds. Name a file of the repository by a relative path.");
            }

            if (depth + 1 > MaxInputDepth)
            {
                throw new SurveyPipelineException(
                    SurveyPipelineFailures.ConfigRefused,
                    string.Create(CultureInfo.InvariantCulture, $"{relative}: inputs are nested more than {MaxInputDepth} deep, which a build does not follow."));
            }

            foreach (var path in found.Where(visited.Add))
            {
                RefuseCommands(root, path, File.ReadAllText(Under(root, path)), depth + 1, visited);
            }
        }
    }

    /// <summary>
    /// Makes the folders the exports of <paramref name="configurations"/> write into that are not
    /// there, each path taken from the folder of the file that gives it, as Therion takes it. One
    /// that cannot be made is left out: its export then fails as it does outside a build.
    /// </summary>
    private static void MakeExportFolders(string root, IEnumerable<string> configurations)
    {
        var left = MaxExportFolders;
        foreach (var configuration in configurations)
        {
            var directory = configuration.Contains('/') ? configuration[..configuration.LastIndexOf('/')] : "";
            foreach (var output in TherionConfigText.ExportOutputs(File.ReadAllText(Under(root, configuration))))
            {
                if (Resolved(directory, output) is not { } path || path.Contains('\uFFFD'))
                {
                    continue;
                }

                var folders = path.Split('/')[..^1];
                if (folders.Length == 0 || CompilesOwnNames.Contains(folders[0], StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var at = root;
                    foreach (var folder in folders)
                    {
                        at = Path.Combine(at, folder);
                        if (UntrustedFiles.EntryExists(at))
                        {
                            if (UntrustedFiles.IsLink(at) || !Directory.Exists(at))
                            {
                                break;
                            }

                            continue;
                        }

                        if (left-- <= 0)
                        {
                            return;
                        }

                        Directory.CreateDirectory(at);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A name this machine's file system does not take: Therion says so in its log.
                }
            }
        }
    }

    /// <summary>A path written in a file of <paramref name="directory"/>, resolved against it; null when it leaves the repository.</summary>
    private static string? Resolved(string directory, string written)
    {
        var path = written.Replace('\\', '/');
        if (path.StartsWith('/') || Path.IsPathRooted(path))
        {
            return null;
        }

        var parts = new List<string>(directory.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return parts.Count == 0 ? null : PipelineDefinition.RelativePath(string.Join('/', parts));
    }

    private static string Under(string root, string relative) =>
        Path.Combine([root, .. relative.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
}
