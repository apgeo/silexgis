// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary><c>survey.loops@1</c>: writes the closed loops a target's log lists as a table, the worst first.</summary>
public sealed class SurveyLoopsStep(PipelineArtefactStore store) : IApiStep
{
    public const string Header =
        "target,relative_error_percent,absolute_error_m,length_m,stations,error_x_m,error_y_m,error_z_m,loop";

    public string Type => PipelineSteps.SurveyLoops;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var (target, file) = ExtraStepFile.Read(context.Request.Parameters);
        var log = context.Request.Inputs.FirstOrDefault(i => i.Port == "log");
        if (log is null || !PipelineArtefactStore.IsBlobName(log.Sha256))
        {
            throw new ApiStepRefusal(PipelineFailureSentences.InputMissing, "The compile left no log to read the loops from.");
        }

        if (log.SizeBytes > ReleaseRecordStep.MaxLogBytes)
        {
            throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The compile's log is larger than a log that is read.");
        }

        string text;
        await using (var stream = store.OpenRead(log.Sha256))
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = await reader.ReadToEndAsync(token);
        }

        var table = Table(target, text)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The compile's log could not be read for its loops.");
        return await ExtraStepFile.WriteAsync(context, file, output => output.WriteAsync(Encoding.UTF8.GetBytes(table), token).AsTask(), token);
    }

    /// <summary>The table for <paramref name="log"/>; null when it is not a log that can be read.</summary>
    public static string? Table(string target, string log)
    {
        if (!TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, log))
        {
            return null;
        }

        IReadOnlyList<TherionLogLoopError> loops;
        try
        {
            loops = TherionLogParser.Parse(log).LoopErrors;
        }
        catch (Exception e) when (e is OverflowException or FormatException)
        {
            return null;
        }

        var table = new StringBuilder(Header).Append("\r\n");
        foreach (var loop in loops.OrderByDescending(l => Math.Abs(l.RelativeErrorPercent)).ThenBy(l => l.Stations, StringComparer.Ordinal))
        {
            table.Append(Text(target)).Append(',')
                .Append(Number(loop.RelativeErrorPercent)).Append(',')
                .Append(Number(loop.AbsoluteError)).Append(',')
                .Append(Number(loop.TotalLength)).Append(',')
                .Append(loop.StationCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Number(loop.ErrorX)).Append(',')
                .Append(Number(loop.ErrorY)).Append(',')
                .Append(Number(loop.ErrorZ)).Append(',')
                .Append(Text(loop.Stations)).Append("\r\n");
        }

        return table.ToString();
    }

    private static string Number(double value) => double.IsFinite(value) ? value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>
    /// A field of text, quoted. A station is named by whoever wrote the survey, and a spreadsheet
    /// runs a field that opens as a formula does: such a field is opened with an apostrophe.
    /// </summary>
    private static string Text(string value)
    {
        var safe = value.TrimStart() is ['=' or '+' or '-' or '@', ..] || value is ['\t' or '\r', ..] ? "'" + value : value;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
