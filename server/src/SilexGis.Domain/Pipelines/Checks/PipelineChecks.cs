// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Checks;

/// <summary>One check of a definition: which, of which target, and when it fails or warns.</summary>
/// <param name="Uses">A name of <see cref="PipelineChecks"/>.</param>
/// <param name="Target">The target whose build it judges; null for every target.</param>
/// <param name="FailOn">By kind of finding, the most there may be before the check fails; null for never.</param>
/// <param name="WarnOn">By kind of finding, the most there may be before the check warns; null for never.</param>
public sealed record PipelineCheck(
    string Uses,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, double>? FailOn,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, double>? WarnOn);

/// <summary>
/// The checks a build can be held to: a closed catalogue, each with the kinds of finding it counts
/// and one reader that counts them.
/// </summary>
/// <remarks>
/// <para>Append kinds; never rename one: a repository's file and an old release's results name them.</para>
/// <para>
/// Every check here reads what the compile left — its log and the model it made — and none reads
/// the repository's own text: a check that does needs a reader made for text nobody vouches for.
/// </para>
/// </remarks>
public static class PipelineChecks
{
    /// <summary>What the compiler's own log says of the build.</summary>
    public const string TherionLog = "quality.therion-log";

    /// <summary>What the model the compile made shows of the survey's legs.</summary>
    public const string SurveyModel = "quality.survey-model";

    /// <summary>A report on the survey's own files: named by the design and not in this version.</summary>
    public const string SurveyReport = "quality.survey-report";

    public const string Errors = "errors";

    public const string Warnings = "warnings";

    /// <summary>The largest relative error of a closed loop, in percent.</summary>
    public const string LoopClosure = "loop-closure";

    /// <summary>How many parts of the survey nothing joins to one another; one for a survey that hangs together.</summary>
    public const string SeparateParts = "separate-parts";

    /// <summary>Legs whose two ends are at one place.</summary>
    public const string ZeroLength = "zero-length";

    /// <summary>The longest leg, in metres: one far longer than any passage sees is usually a slip of the pen.</summary>
    public const string LongestLeg = "longest-leg";

    /// <summary>Legs with no passage dimensions at either end.</summary>
    public const string NoDimensions = "no-dimensions";

    /// <summary>The most checks one definition may have.</summary>
    public const int MaxChecks = 16;

    /// <summary>The kinds of finding of each check, in the order its results list them.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Kinds { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [TherionLog] = [Errors, Warnings, LoopClosure, SeparateParts],
            [SurveyModel] = [ZeroLength, LongestLeg, NoDimensions],
        };

    /// <summary>
    /// The results of <paramref name="checks"/> for <paramref name="targets"/>, in the checks' order
    /// and then the targets'. <paramref name="measured"/> answers what was counted for a check and a
    /// target, or why nothing was.
    /// </summary>
    public static IReadOnlyList<CheckResult> Judge(
        IReadOnlyList<PipelineCheck> checks, IReadOnlyList<string> targets, Func<string, string, CheckMeasure> measured)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(measured);
        return
        [
            .. from check in checks
               from target in targets
               where check.Target is null || check.Target == target
               select Judge(check, target, measured(check.Uses, target)),
        ];
    }

    private static CheckResult Judge(PipelineCheck check, string target, CheckMeasure measure)
    {
        if (measure.Counts is not { } counts)
        {
            // A check that could not be made says nothing good of the build: one that may fail holds
            // the build back as a failed one does.
            return new CheckResult(check.Uses, target, CheckResult.NotMade, [], measure.Reason ?? CheckMeasure.Unreadable, check.FailOn is not null);
        }

        var findings = new List<CheckFinding>();
        var uncounted = new List<string>();
        foreach (var kind in Kinds.GetValueOrDefault(check.Uses) ?? [])
        {
            // A kind that could not be counted is no pass: the check was not made whole.
            if (!counts.TryGetValue(kind, out var found))
            {
                if (check.FailOn?.ContainsKey(kind) == true || check.WarnOn?.ContainsKey(kind) == true)
                {
                    uncounted.Add(kind);
                }

                continue;
            }

            if (Over(check.FailOn, kind, found) is { } failAt)
            {
                findings.Add(new CheckFinding(kind, CheckFinding.Fail, found, failAt));
            }
            else if (Over(check.WarnOn, kind, found) is { } warnAt)
            {
                findings.Add(new CheckFinding(kind, CheckFinding.Warn, found, warnAt));
            }
        }

        if (uncounted.Count > 0 && !findings.Any(f => f.Level == CheckFinding.Fail))
        {
            return new CheckResult(
                check.Uses, target, CheckResult.NotMade, findings, CheckMeasure.Unreadable, uncounted.Any(k => check.FailOn?.ContainsKey(k) == true));
        }

        var outcome = findings.Any(f => f.Level == CheckFinding.Fail) ? CheckResult.Failed
            : findings.Count > 0 ? CheckResult.Warned
            : CheckResult.Passed;
        return new CheckResult(check.Uses, target, outcome, findings, null, check.FailOn is not null);
    }

    private static double? Over(IReadOnlyDictionary<string, double>? limits, string kind, double found) =>
        limits is not null && limits.TryGetValue(kind, out var limit) && found > limit ? limit : null;
}

/// <summary>What was counted for a check of one target, by kind; or why nothing could be.</summary>
public sealed record CheckMeasure(IReadOnlyDictionary<string, double>? Counts, string? Reason = null)
{
    /// <summary>The build was not compiled, so there is nothing to check.</summary>
    public const string NotCompiled = "not-compiled";

    /// <summary>What the check reads was not made, or could not be read.</summary>
    public const string Unreadable = "unreadable";

    /// <summary>What the check reads is larger than it reads.</summary>
    public const string TooLarge = "too-large";

    public static CheckMeasure Not(string reason) => new(null, reason);
}

/// <summary>One thing a check found over its limit.</summary>
/// <param name="Kind">The kind of finding.</param>
/// <param name="Level"><c>fail</c> or <c>warn</c>.</param>
/// <param name="Found">How many; for a loop how many percent, for a leg how many metres.</param>
/// <param name="Limit">The most the definition allows.</param>
public sealed record CheckFinding(string Kind, string Level, double Found, double Limit)
{
    public const string Fail = "fail";

    public const string Warn = "warn";
}

/// <summary>What one check said of one target. Figures only: no survey's or station's name, no place.</summary>
/// <param name="Check">The check's name in the catalogue.</param>
/// <param name="Target">The target judged.</param>
/// <param name="Outcome"><c>passed</c>, <c>warned</c>, <c>failed</c> or <c>not-made</c>.</param>
/// <param name="Findings">What was over a limit.</param>
/// <param name="Reason">For a check not made: why.</param>
/// <param name="Required">Whether the definition says when the check fails, so that it holds a build back when it could not be made.</param>
public sealed record CheckResult(
    string Check,
    string Target,
    string Outcome,
    IReadOnlyList<CheckFinding> Findings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Reason = null,
    bool Required = false)
{
    public const string Passed = "passed";

    public const string Warned = "warned";

    public const string Failed = "failed";

    public const string NotMade = "not-made";

    /// <summary>Whether the result keeps its build from being published by itself: a failure, or a check that may fail and could not be made.</summary>
    [JsonIgnore]
    public bool Blocks => Outcome == Failed || (Outcome == NotMade && Required);
}

/// <summary>The results of a build's checks as one document, <c>silexgis/check-report@1</c>, and as a release keeps them.</summary>
public static class CheckReport
{
    public const string Schema = "silexgis/check-report@1";

    /// <summary>The member of a checks step's result data that holds the results.</summary>
    public const string ResultsMember = "checks";

    /// <summary>The largest document read: sixteen checks of sixteen targets come nowhere near it.</summary>
    public const int MaxBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The results as the list a release keeps.</summary>
    public static string Write(IReadOnlyList<CheckResult> results) => JsonSerializer.Serialize(results, Json);

    /// <summary>The results as the document a checks step writes: the same results give the same bytes.</summary>
    public static byte[] ToBytes(IReadOnlyList<CheckResult> results) =>
        JsonSerializer.SerializeToUtf8Bytes(new Document(Schema, results), Json);

    /// <summary>The results of a document a checks step wrote; null when it is not one.</summary>
    public static IReadOnlyList<CheckResult>? FromBytes(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<Document>(bytes, Json) is { Schema: Schema, Results: { } results }
                && results.All(r => r is { Check: not null, Target: not null, Outcome: not null, Findings: not null })
                ? results
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The results a release keeps; none when they cannot be read.</summary>
    public static IReadOnlyList<CheckResult> Read(string? results)
    {
        try
        {
            var read = results is null ? null : JsonSerializer.Deserialize<IReadOnlyList<CheckResult?>>(results, Json);
            return [.. (read ?? []).OfType<CheckResult>().Where(r => r is { Check: not null, Target: not null, Outcome: not null, Findings: not null })];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The results a checks step said it found, from its result data; none when it has none.</summary>
    public static IReadOnlyList<CheckResult> OfResultData(string? resultData)
    {
        if (resultData is null)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(resultData);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(ResultsMember, out var results)
                ? Read(results.GetRawText())
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Whether a release with these results is kept from being published by itself.</summary>
    public static bool Blocks(string? results) => Read(results).Any(r => r.Blocks);

    private sealed record Document(string Schema, IReadOnlyList<CheckResult> Results);
}
