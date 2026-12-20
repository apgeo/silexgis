// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.PipelineLint;

/// <summary>
/// The command line: which files, which format, which templates; what each file is found to be, and
/// the exit code.
/// </summary>
/// <remarks>
/// <para>
/// A file is read and checked exactly as a build reads and checks a repository's file, by the same
/// reader and validator, against the templates shipped with SilexGIS and any given with
/// <c>--templates</c>. What a build would say is said here; what only a build can know — whether the
/// Therion configuration is in the commit, whether the project compiles — is not, except that
/// <c>--strict</c> looks for the configuration beside the file.
/// </para>
/// <para>
/// Exit codes: 0 nothing wrong; 1 at least one problem (with <c>--strict</c>, also a warning of the
/// checker's own); 2 the program was used wrongly or a file could not be read. The program opens no
/// socket and writes no file: everything goes to standard output and standard error.
/// </para>
/// </remarks>
public static class LintProgram
{
    public const int ExitClean = 0;
    public const int ExitProblems = 1;
    public const int ExitUsage = 2;

    /// <summary>A file extends an installation's template the checker was not given; its inputs are not checked.</summary>
    public const string TemplateNotGivenCode = "lint.template_not_given";

    /// <summary>With <c>--strict</c>: a target's Therion configuration is not a file beside the pipeline file.</summary>
    public const string ThconfigMissingCode = "lint.thconfig_missing";

    /// <summary>The prefix of the checker's own warnings, which <c>--strict</c> counts as problems.</summary>
    public const string OwnCodePrefix = "lint.";

    /// <summary>The largest template document read from <c>--templates</c>, the same cap the server puts on one.</summary>
    public const int MaxTemplateBytes = 65_536;

    private const string Name = "silexgis-pipeline-lint";

    private const string Usage = """
        Usage:
          silexgis-pipeline-lint [--format text|json|github] [--templates <folder>] [--strict]
                                 [--max-targets <n>] [<file>...]
          silexgis-pipeline-lint --print-schema therion-1.json|pipeline-template-1.json
          silexgis-pipeline-lint --version

        Checks SilexGIS pipeline files (default: silexgis.pipeline.yaml in the working directory) as a
        SilexGIS build would, before any build. Exit code 0: nothing wrong; 1: problems; 2: wrong use,
        or a file could not be read.

        --max-targets says what the server the file is meant for allows, which the checker cannot
        know: the most targets a file may build (default 16, the most any server allows).
        """;

    /// <summary>Runs the checker with <paramref name="args"/>, as from <paramref name="workingDirectory"/>.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(workingDirectory);

        if (!LintOptions.TryParse(args, out var options, out var error))
        {
            stderr.WriteLine($"{Name}: {error}");
            stderr.WriteLine(Usage);
            return ExitUsage;
        }

        if (options.Help)
        {
            stdout.WriteLine(Usage);
            return ExitClean;
        }

        if (options.Version)
        {
            stdout.WriteLine($"{Name} {VersionText()}");
            return ExitClean;
        }

        if (options.PrintSchema is { } schemaName)
        {
            if (!PipelineSchemas.Published.TryGetValue(schemaName, out var schema))
            {
                stderr.WriteLine($"{Name}: there is no schema '{PipelineFile.Quote(schemaName)}'; the names are {string.Join(", ", PipelineSchemas.Published.Keys)}.");
                return ExitUsage;
            }

            // Byte for byte as the server serves it: no line break added.
            stdout.Write(schema);
            stdout.Flush();
            return ExitClean;
        }

        var reports = new List<LintReport>();
        var unreadable = false;
        var catalogue = TemplateCatalogue.BuiltInOnly;
        if (options.Templates is { } folder)
        {
            var directory = Path.GetFullPath(Path.Combine(workingDirectory, folder));
            if (!Directory.Exists(directory))
            {
                stderr.WriteLine($"{Name}: the templates folder {Display(directory, workingDirectory)} does not exist.");
                return ExitUsage;
            }

            var (given, templateReports, templatesUnreadable) = ReadTemplates(directory, workingDirectory, stderr);
            catalogue = catalogue.With(given);
            reports.AddRange(templateReports);
            unreadable |= templatesUnreadable;
        }

        var files = options.Files.Count > 0 ? options.Files : [PipelineDefinition.FileName];
        foreach (var file in files)
        {
            var path = Path.GetFullPath(Path.Combine(workingDirectory, file));
            var display = Display(path, workingDirectory);
            if (ReadFile(path, PipelineFile.MaxBytes) is not { } bytes)
            {
                stderr.WriteLine($"{Name}: cannot read {LintFormats.Printable(display)}: it is not a file that can be read.");
                unreadable = true;
                continue;
            }

            reports.Add(new LintReport(display, CheckFile(bytes, path, catalogue, options.Strict, options.Limits)));
        }

        LintFormats.Write(options.Format, reports, stdout);
        stdout.Flush();
        if (unreadable)
        {
            return ExitUsage;
        }

        var failed = reports.Any(r => r.Check.Problems.Count > 0
            || (options.Strict && r.Check.Warnings.Any(w => w.Code.StartsWith(OwnCodePrefix, StringComparison.Ordinal))));
        return failed ? ExitProblems : ExitClean;
    }

    /// <summary>One pipeline file, read and checked as a build would, with the checker's own additions.</summary>
    private static PipelineCheck CheckFile(byte[] bytes, string path, TemplateCatalogue catalogue, bool strict, PipelineFileLimits limits)
    {
        var read = PipelineYamlReader.Read(bytes);
        if (read.Problem is { } refused)
        {
            return PipelineFileCheck.Refused(refused);
        }

        var root = read.Root!;
        PipelineCheck check;
        if (NotGiven(root, catalogue) is { } reference)
        {
            check = CheckWithoutTemplate(root, read, catalogue, reference, limits);
        }
        else
        {
            check = PipelineFileCheck.Check(root, read.Positions, read.PlainScalars, catalogue, limits);
        }

        if (strict && check.Valid)
        {
            var folder = Path.GetDirectoryName(path) ?? ".";
            var missing = new List<PipelineProblem>();
            for (var i = 0; i < check.Targets.Count; i++)
            {
                var target = check.Targets[i];
                var configuration = Path.Combine([folder, .. target.Thconfig.Split('/')]);
                if (!File.Exists(configuration))
                {
                    var pointer = JsonPointers.Append(JsonPointers.Append("/targets", i), "thconfig");
                    var at = read.Positions.Find(pointer) ?? WhereGiven(root, read.Positions, target.Thconfig);
                    missing.Add(new PipelineProblem(
                        ThconfigMissingCode,
                        $"The Therion configuration '{PipelineFile.Quote(target.Thconfig)}' of target {i + 1} is not a file beside the pipeline file.",
                        at?.Line,
                        at?.Column,
                        pointer));
                }
            }

            check = check with { Warnings = [.. check.Warnings, .. missing] };
        }

        return check;
    }

    /// <summary>
    /// Where a target's configuration was written when the target came from a template: the input
    /// that holds that path, else the line naming the template.
    /// </summary>
    private static FilePosition? WhereGiven(JsonObject root, FilePositions positions, string thconfig)
    {
        if (root["inputs"] is JsonObject inputs)
        {
            foreach (var (name, value) in inputs)
            {
                if (value is JsonValue text && text.TryGetValue<string>(out var path)
                    && PipelineDefinition.RelativePath(path) == thconfig
                    && positions.Find(JsonPointers.Append("/inputs", name)) is { } found)
                {
                    return found;
                }
            }
        }

        return positions.Find("/extends") ?? positions.Find("");
    }

    /// <summary>The reference a file extends when it is an installation's template the checker was not given; else null.</summary>
    private static string? NotGiven(JsonObject root, TemplateCatalogue catalogue) =>
        root["extends"] is JsonValue value && value.TryGetValue<string>(out var reference)
        && PipelineTemplates.TryParseReference(reference, out var name, out _)
        && PipelineTemplates.NamespaceOf(name) == PipelineTemplates.LocalNamespace
        && catalogue.Find(reference, PipelineDefinition.TherionProjectKind) is null
            ? reference
            : null;

    /// <summary>
    /// A file whose installation template was not given: everything but the inputs is checked, with a
    /// stand-in for the template that accepts any inputs. When the file gives its own targets they
    /// are checked as a build would check them; when it takes them from the template, nothing more
    /// can be said of them here.
    /// </summary>
    private static PipelineCheck CheckWithoutTemplate(
        JsonObject root, PipelineYamlDocument read, TemplateCatalogue catalogue, string reference, PipelineFileLimits limits)
    {
        PipelineTemplates.TryParseReference(reference, out var name, out var version);
        var ownTargets = root.ContainsKey("targets");
        var standIn = new PipelineTemplate(
            name,
            version,
            PipelineDefinition.TherionProjectKind,
            "Not given",
            """{"type":"object"}""",
            ownTargets ? "{}" : """{"targets":[{"id":"main","thconfig":"thconfig"}]}""");
        var check = PipelineFileCheck.Check(root, read.Positions, read.PlainScalars, catalogue.With([standIn]), limits);
        var warning = new PipelineProblem(
            TemplateNotGivenCode,
            $"The file extends {reference}, an installation's own template that was not given with --templates, so its inputs were not checked.",
            read.Positions.Find("/extends")?.Line,
            read.Positions.Find("/extends")?.Column,
            "/extends");
        return check with
        {
            TemplateState = null,
            Targets = ownTargets ? check.Targets : [],
            Warnings = [.. check.Warnings.Where(w => w.Code != PipelineFileCheck.TemplateLocalCode), warning],
        };
    }

    /// <summary>
    /// The template documents of a folder, each checked as the server checks a template when it is
    /// saved; those that pass are added as the installation's own.
    /// </summary>
    private static (List<PipelineTemplate> Given, List<LintReport> Reports, bool Unreadable) ReadTemplates(
        string directory, string workingDirectory, TextWriter stderr)
    {
        var given = new List<PipelineTemplate>();
        var reports = new List<LintReport>();
        var unreadable = false;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var display = Display(path, workingDirectory);
            if (ReadFile(path, MaxTemplateBytes) is not { } bytes)
            {
                stderr.WriteLine($"{Name}: cannot read {LintFormats.Printable(display)}: it is not a file that can be read.");
                unreadable = true;
                continue;
            }

            var problems = TemplateProblems(bytes, given, out var template);
            if (template is not null)
            {
                given.Add(template);
            }

            reports.Add(new LintReport(display, problems.Count > 0
                ? PipelineFileCheck.Refused(problems)
                : new PipelineCheck(true, [], template!.Reference, PipelineTemplateState.Published, [], [])));
        }

        return (given, reports, unreadable);
    }

    private static List<PipelineProblem> TemplateProblems(byte[] bytes, List<PipelineTemplate> given, out PipelineTemplate? template)
    {
        template = null;
        if (bytes.Length > MaxTemplateBytes)
        {
            return [new PipelineProblem(PipelineTemplateRules.DocumentCode, $"The template is larger than {MaxTemplateBytes / 1024} KiB.")];
        }

        JsonObject document;
        try
        {
            if (JsonNode.Parse(bytes) is not JsonObject parsed)
            {
                return [new PipelineProblem(PipelineTemplateRules.DocumentCode, "The template is not a JSON object.")];
            }

            document = parsed;
        }
        catch (JsonException)
        {
            return [new PipelineProblem(PipelineTemplateRules.DocumentCode, "The template is not JSON.")];
        }

        var problems = PipelineTemplateRules.Check(document).ToList();
        if (problems.Count > 0)
        {
            return problems;
        }

        var read = PipelineTemplates.FromDocument(document.ToJsonString());
        if (PipelineTemplates.NamespaceOf(read.Name) != PipelineTemplates.LocalNamespace)
        {
            return [new PipelineProblem(
                PipelineTemplateRules.DocumentCode,
                $"A template given to the checker is an installation's own, named {PipelineTemplates.LocalNamespace}/<name>.",
                Pointer: "/name")];
        }

        if (given.Any(t => t.Reference == read.Reference))
        {
            return [new PipelineProblem(PipelineTemplateRules.DocumentCode, $"Another file gives {read.Reference} already.", Pointer: "/name")];
        }

        template = read with { BuiltIn = false, State = PipelineTemplateState.Published };
        return [];
    }

    /// <summary>The file's bytes, at most one more than <paramref name="limit"/> so an oversize file is refused without being read whole; null when it is not a readable file.</summary>
    private static byte[]? ReadFile(string path, int limit)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[limit + 1];
            var total = 0;
            int count;
            while (total < buffer.Length && (count = stream.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += count;
            }

            return buffer[..total];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A path as it is reported: relative to the working directory, with forward slashes, when it is inside it; else whole.</summary>
    internal static string Display(string path, string workingDirectory)
    {
        var relative = Path.GetRelativePath(workingDirectory, path);
        var inside = !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith("../", StringComparison.Ordinal);
        var shown = inside ? relative : path;
        return shown.Replace('\\', '/');
    }

    private static string VersionText() =>
        typeof(LintProgram).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(LintProgram).Assembly.GetName().Version?.ToString()
        ?? "unknown";
}

/// <summary>One file and what was found of it.</summary>
public sealed record LintReport(string File, PipelineCheck Check);
