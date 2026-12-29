// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary><c>quality.therion-log</c>: the errors, the warnings, the worst loop and the separate parts the compiler's log names.</summary>
public sealed class TherionLogCheckReader(PipelineArtefactStore store) : ICheckReader
{
    public string Check => PipelineChecks.TherionLog;

    public async Task<CheckMeasure> MeasureAsync(IReadOnlyList<PipelineArtefact> compiled, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (compiled.FirstOrDefault(a => a.Port == "log") is not { } log || !PipelineArtefactStore.IsBlobName(log.Sha256))
        {
            return CheckMeasure.Not(CheckMeasure.Unreadable);
        }

        if (log.SizeBytes > ReleaseRecordStep.MaxLogBytes)
        {
            return CheckMeasure.Not(CheckMeasure.TooLarge);
        }

        try
        {
            await using var stream = store.OpenRead(log.Sha256);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Measure(await reader.ReadToEndAsync(ct));
        }
        catch (IOException)
        {
            return CheckMeasure.Not(CheckMeasure.Unreadable);
        }
    }

    /// <summary>What <paramref name="log"/> says, by kind.</summary>
    /// <remarks>
    /// A survey without a loop has none badly closed: 0. How many parts the survey is in is left out
    /// when the log does not say, so that a check asking for it is not made rather than passed.
    /// </remarks>
    public static CheckMeasure Measure(string log)
    {
        if (!TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, log))
        {
            return CheckMeasure.Not(CheckMeasure.Unreadable);
        }

        TherionLogSummary summary;
        try
        {
            summary = TherionLogParser.Parse(log);
        }
        catch (Exception e) when (e is OverflowException or FormatException)
        {
            // A project can have the compiler print a figure no survey has; the log is then no log to judge by.
            return CheckMeasure.Not(CheckMeasure.Unreadable);
        }

        var loops = summary.LoopErrors.Select(l => Math.Abs(l.RelativeErrorPercent)).ToList();
        if (loops.Any(l => !double.IsFinite(l)))
        {
            return CheckMeasure.Not(CheckMeasure.Unreadable);
        }

        var counts = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            [PipelineChecks.Errors] = summary.Errors.Count(),
            [PipelineChecks.Warnings] = summary.Warnings.Count(),
            [PipelineChecks.LoopClosure] = loops.Count > 0 ? loops.Max() : 0,
        };
        if (summary.ConnectedComponents is { } parts)
        {
            counts[PipelineChecks.SeparateParts] = parts;
        }

        return new CheckMeasure(counts);
    }
}
