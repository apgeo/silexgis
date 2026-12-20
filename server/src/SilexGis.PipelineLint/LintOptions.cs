// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;

namespace SilexGis.PipelineLint;

/// <summary>The output formats: one line per finding, a JSON array of results, or workflow commands a CI job shows on the commit.</summary>
public enum LintFormat
{
    Text,
    Json,
    GitHub,
}

/// <summary>The command line, read.</summary>
public sealed record LintOptions(
    LintFormat Format,
    string? Templates,
    bool Strict,
    string? PrintSchema,
    bool Version,
    bool Help,
    IReadOnlyList<string> Files)
{
    /// <summary>What the server the file is meant for allows: <c>--max-targets</c>; the widest when not given.</summary>
    public PipelineFileLimits Limits { get; init; } = PipelineFileLimits.Widest;

    /// <summary>Reads <paramref name="args"/>; false, with the reason, when they are not a command line this program takes.</summary>
    public static bool TryParse(IReadOnlyList<string> args, out LintOptions options, out string? error)
    {
        var format = LintFormat.Text;
        string? templates = null;
        string? printSchema = null;
        var strict = false;
        var version = false;
        var help = false;
        var files = new List<string>();
        var onlyFiles = false;
        var maxTargets = PipelineFileLimits.MostTargets;
        var limitsGiven = false;
        options = new LintOptions(format, null, false, null, false, false, files);

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (onlyFiles || arg == "-" || !arg.StartsWith('-'))
            {
                files.Add(arg);
                continue;
            }

            var (name, inline) = arg.IndexOf('=', StringComparison.Ordinal) is var eq and > 0 ? (arg[..eq], arg[(eq + 1)..]) : (arg, null);
            switch (name)
            {
                case "--":
                    onlyFiles = true;
                    continue;
                case "--strict" when inline is null:
                    strict = true;
                    continue;
                case "--version" when inline is null:
                    version = true;
                    continue;
                case "--help" or "-h" when inline is null:
                    help = true;
                    continue;
                case "--format" or "--templates" or "--print-schema" or "--max-targets":
                    var value = inline ?? (i + 1 < args.Count ? args[++i] : null);
                    if (string.IsNullOrEmpty(value))
                    {
                        error = $"{name} needs a value.";
                        return false;
                    }

                    if (name == "--format")
                    {
                        LintFormat? parsed = value switch
                        {
                            "text" => LintFormat.Text,
                            "json" => LintFormat.Json,
                            "github" => LintFormat.GitHub,
                            _ => null,
                        };
                        if (parsed is null)
                        {
                            error = "--format is one of text, json, github.";
                            return false;
                        }

                        format = parsed.Value;
                    }
                    else if (name == "--max-targets")
                    {
                        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var most)
                            || most < 1 || most > PipelineFileLimits.MostTargets)
                        {
                            error = $"--max-targets is a whole number from 1 to {PipelineFileLimits.MostTargets}.";
                            return false;
                        }

                        maxTargets = most;
                        limitsGiven = true;
                    }
                    else if (name == "--templates")
                    {
                        templates = value;
                    }
                    else
                    {
                        printSchema = value;
                    }

                    continue;
                default:
                    error = $"there is no option '{Printable(name)}'.";
                    return false;
            }
        }

        if ((printSchema is not null || version) && (files.Count > 0 || templates is not null || strict || limitsGiven))
        {
            error = "--print-schema and --version take nothing else.";
            return false;
        }

        options = new LintOptions(format, templates, strict, printSchema, version, help, files)
        {
            Limits = new PipelineFileLimits(maxTargets),
        };
        error = null;
        return true;
    }

    private static string Printable(string text) => LintFormats.Printable(text.Length > 40 ? text[..40] + "…" : text);
}
