// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.PipelineLint;

/// <summary>The three ways a result is written: text lines, a JSON array, and workflow commands.</summary>
/// <remarks>
/// <para>
/// Sentences are the server's own, which never quote a file beyond a key or an id, clipped and with
/// control characters replaced. A path is the one thing here a person chose freely — a file may be
/// called anything — so every format makes it safe for where it goes: the text format replaces
/// control characters, JSON escapes as JSON does, and a workflow command escapes it as its data and
/// properties must be escaped.
/// </para>
/// <para>
/// A workflow command (<c>::error file=…,line=…,col=…,title=…::message</c>) is read by GitHub
/// Actions and Forgejo Actions from the job's output and shown on the commit. Its message is escaped
/// as data (<c>%</c>, carriage return, line feed) and every property also for <c>:</c> and <c>,</c>,
/// which end a property. Without that a path holding <c>,</c> or <c>:</c> moves the annotation, and
/// a <c>%</c> in a sentence garbles it; a line break could start a second command.
/// </para>
/// </remarks>
public static class LintFormats
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Write(LintFormat format, IReadOnlyList<LintReport> reports, TextWriter output)
    {
        switch (format)
        {
            case LintFormat.Json:
                output.WriteLine(JsonSerializer.Serialize(reports.Select(JsonReport).ToList(), Json));
                break;
            case LintFormat.GitHub:
                foreach (var report in reports)
                {
                    foreach (var problem in report.Check.Problems)
                    {
                        output.WriteLine(Command("error", report.File, problem));
                    }

                    foreach (var warning in report.Check.Warnings)
                    {
                        output.WriteLine(Command("warning", report.File, warning));
                    }
                }

                break;
            default:
                foreach (var report in reports)
                {
                    var file = Printable(report.File);
                    foreach (var problem in report.Check.Problems)
                    {
                        output.WriteLine($"{Where(file, problem)}: {problem.Code}: {problem.Message}{PointerNote(problem)}");
                    }

                    foreach (var warning in report.Check.Warnings)
                    {
                        output.WriteLine($"{Where(file, warning)}: warning: {warning.Code}: {warning.Message}{PointerNote(warning)}");
                    }

                    if (report.Check.Problems.Count == 0 && report.Check.Warnings.Count == 0)
                    {
                        output.WriteLine($"{file}: ok");
                    }
                }

                break;
        }
    }

    /// <summary>A workflow command for one finding: its file, line and column, its code as the title, and its sentence.</summary>
    public static string Command(string kind, string file, PipelineProblem finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var properties = new StringBuilder("file=").Append(Property(file));
        if (finding.Line is { } line)
        {
            properties.Append(",line=").Append(line.ToString(CultureInfo.InvariantCulture));
            if (finding.Column is { } column)
            {
                properties.Append(",col=").Append(column.ToString(CultureInfo.InvariantCulture));
            }
        }

        properties.Append(",title=").Append(Property(finding.Code));
        return $"::{kind} {properties}::{Data(finding.Message)}";
    }

    /// <summary>A workflow command's message: <c>%</c>, carriage return and line feed escaped.</summary>
    public static string Data(string text) =>
        text.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal);

    /// <summary>A workflow command's property value: escaped as data, and <c>:</c> and <c>,</c> as well.</summary>
    public static string Property(string text) =>
        Data(text)
            .Replace(":", "%3A", StringComparison.Ordinal)
            .Replace(",", "%2C", StringComparison.Ordinal);

    /// <summary>Text with every control character replaced, so a file's name cannot add a line to the text output.</summary>
    public static string Printable(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Concat(text.Select(c => char.IsControl(c) ? '?' : c));
    }

    private static string Where(string file, PipelineProblem finding) =>
        finding.Line is { } line
            ? $"{file}:{line.ToString(CultureInfo.InvariantCulture)}:{(finding.Column ?? 1).ToString(CultureInfo.InvariantCulture)}"
            : file;

    // A template document is JSON and has no lines to name; its findings say where by pointer.
    private static string PointerNote(PipelineProblem finding) =>
        finding.Line is null && !string.IsNullOrEmpty(finding.Pointer) ? $" (at {Printable(finding.Pointer)})" : "";

    private static object JsonReport(LintReport report) => new
    {
        file = report.File,
        valid = report.Check.Valid,
        problems = report.Check.Problems.Select(Finding).ToList(),
        template = report.Check.Template,
        templateState = PipelineFileCheck.StateName(report.Check.TemplateState),
        targets = report.Check.Targets.Select(t => new
        {
            id = t.Id,
            thconfig = t.Thconfig,
            scale = t.Scale,
            outputs = t.Outputs?.Select(o => new { id = o.Id, export = o.Export }).ToList(),
        }).ToList(),
        warnings = report.Check.Warnings.Select(Finding).ToList(),
    };

    private static object Finding(PipelineProblem p) =>
        new { code = p.Code, message = p.Message, line = p.Line, column = p.Column, pointer = p.Pointer };
}
