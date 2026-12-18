// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The one grammar of a name a pipeline file gives — a target's id, an output's id — held to by the
/// file's schema, the plan's schema, the step parameters' schemas and <see cref="RunPlan.Problems"/>
/// alike, so whatever the plan would refuse the file refuses first, at its line.
/// </summary>
/// <remarks>
/// <para>
/// A name starts with a lower-case letter, holds lower-case letters, digits and single hyphens, and
/// ends in a letter or a digit: <c>main</c>, <c>plan-2</c>; never <c>2024-main</c>, <c>a--b</c> or
/// <c>main-</c>. At most <see cref="MaxLength"/> characters, the width of the columns that keep it.
/// A step made for a target is <c>compile.</c> and the name, which is always a valid step id.
/// </para>
/// <para>
/// Every pattern of the pipeline's schemas ends in <see cref="EndOfText"/> rather than <c>$</c>.
/// JSON Schema reads a pattern as ECMA-262, where <c>$</c> is the end of the text; the schema
/// library here reads it as a .NET pattern, where <c>$</c> also matches before a final line feed,
/// so <c>"main\n"</c> would pass the server and fail every editor. A negative lookahead for any
/// character means the end of the text in both, and <c>\z</c>, which only .NET has, is kept for
/// the compiled patterns that never leave the server.
/// </para>
/// </remarks>
public static partial class PipelineNames
{
    public const int MaxLength = 40;

    /// <summary>The end of the text, the same in ECMA-262 and in .NET.</summary>
    public const string EndOfText = @"(?![\s\S])";

    /// <summary>The grammar, as a pattern both dialects read alike; the length is checked beside it.</summary>
    public const string Pattern = @"^[a-z](?:-?[a-z0-9])*" + EndOfText;

    /// <summary>Whether <paramref name="text"/> is a name: of the grammar and at most <see cref="MaxLength"/> characters.</summary>
    public static bool IsName(string? text) => text is { Length: > 0 and <= MaxLength } && NamePattern().IsMatch(text);

    /// <summary>
    /// Whether <paramref name="text"/> can be an output's id: a name, or the catalogue name of an
    /// export, which is the id of an output the file gave by its short name (<c>3d</c> among them).
    /// </summary>
    public static bool IsOutputId(string? text) => IsName(text) || (text is not null && SurveyOutputs.Catalogue.Contains(text, StringComparer.Ordinal));

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
