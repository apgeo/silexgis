// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>quality.check@1</c>: judges what a build's compiles left against the limits of the
/// definition's checks, and writes the results for the release to keep.
/// </summary>
/// <remarks>
/// <para>
/// A failed check is a finding, not a failure of the step: the build and its release stand, and the
/// release says what was found. What such a release may not do by itself is decided where releases
/// are published.
/// </para>
/// <para>
/// The document holds nothing that differs between two builds of the same files — no time, no
/// commit, no build — so a commit that changes nothing gives the same document, and the release
/// recorded before stands.
/// </para>
/// </remarks>
public sealed class QualityCheckStep(SilexGisDbContext db, IEnumerable<ICheckReader> readers) : IApiStep
{
    /// <summary>The document's name in <c>out/</c>.</summary>
    public const string DocumentFile = "checks.json";

    public string Type => PipelineSteps.QualityCheck;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var request = context.Request;
        if (CheckParameters.ReadChecks(request.Parameters) is not { Count: > 0 } checks
            || CheckParameters.ReadTargets(request.Parameters) is not { Count: > 0 } targets)
        {
            throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The build's checks could not be read from its plan.");
        }

        var compiles = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == request.RunId && s.StepId.StartsWith(PipelinePlanner.CompileStepPrefix))
            .Select(s => new { s.Id, s.StepId })
            .ToDictionaryAsync(s => s.StepId, s => s.Id, StringComparer.Ordinal, token);

        // Each check is counted once for a target, whatever its limits.
        var measured = new Dictionary<(string Check, string Target), CheckMeasure>();
        foreach (var target in targets)
        {
            if (!compiles.TryGetValue(PipelinePlanner.CompileStepPrefix + target, out var compile))
            {
                throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "A target to check has no compile in its build.");
            }

            var files = await db.PipelineArtefacts.AsNoTracking().Where(a => a.PipelineStepRunId == compile).ToListAsync(token);
            foreach (var uses in checks.Where(c => c.Target is null || c.Target == target).Select(c => c.Uses).Distinct(StringComparer.Ordinal))
            {
                var reader = readers.FirstOrDefault(r => r.Check == uses)
                    ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The build asks for a check this server does not make.");
                measured[(uses, target)] = await reader.MeasureAsync(files, token);
            }
        }

        var results = PipelineChecks.Judge(checks, targets, (uses, target) => measured[(uses, target)]);
        var bytes = CheckReport.ToBytes(results);
        await File.WriteAllBytesAsync(Path.Combine(context.Folders.Output, DocumentFile), bytes, token);
        foreach (var result in results)
        {
            context.Log.Write(StepLogStreams.Engine, Line(result));
        }

        return new StepResult(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [new StepResultOutput("report", DocumentFile, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length)],
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, object> { [CheckReport.ResultsMember] = results }, JsonSerializerOptions.Web));
    }

    private static string Line(CheckResult result)
    {
        var findings = result.Findings.Select(f => string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{f.Kind} {f.Found:0.##}, more than {f.Limit:0.##} ({f.Level})"));
        return $"{result.Check} of {result.Target}: {result.Outcome}"
            + (result.Reason is { } reason ? $" ({reason})" : string.Empty)
            + (result.Findings.Count > 0 ? ": " + string.Join("; ", findings) : string.Empty)
            + "\n";
    }
}

/// <summary>The checks a plan gives a step, as the planner wrote them.</summary>
internal static class CheckParameters
{
    /// <summary>The checks of <paramref name="parameters"/>; null when it has none or they are not what the planner writes.</summary>
    public static IReadOnlyList<PipelineCheck>? ReadChecks(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        try
        {
            return checks.Deserialize<List<PipelineCheck>>(JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string>? ReadTargets(JsonElement parameters) =>
        parameters.TryGetProperty("targets", out var targets) && targets.ValueKind == JsonValueKind.Array
        && targets.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String)
            ? [.. targets.EnumerateArray().Select(t => t.GetString()!)]
            : null;
}
