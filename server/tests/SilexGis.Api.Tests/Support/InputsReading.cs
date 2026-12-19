// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Steps;

namespace SilexGis.Api.Tests.Support;

/// <summary>One entry of an invented snapshot: a file with its bytes, or a link to another name.</summary>
internal sealed record SnapshotEntry(string Name, byte[]? Bytes, string? LinkTo = null)
{
    public static SnapshotEntry Text(string name, string text) => new(name, Encoding.UTF8.GetBytes(text));
}

/// <summary>What one reading of a snapshot gave.</summary>
internal sealed record InputsReadingOutcome(StepResult Result, byte[]? Document, string Log)
{
    public JsonElement Data => Result.Data!.Value;

    public JsonElement Parsed => JsonDocument.Parse(Document!).RootElement;

    public IReadOnlyList<string> Paths => [.. Parsed.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()!)];
}

/// <summary>
/// Runs <c>therion.inputs@1</c> by itself, as the engine hands it an attempt: a snapshot made of
/// the given entries (or of a directory on disk), the parameters the planner would give it.
/// </summary>
internal static class InputsReading
{
    public static JsonObject Parameters(string thconfig, IReadOnlyList<string>? exports = null, int scale = 500, bool scaleGiven = false, bool everyCommit = false) => new()
    {
        ["thconfig"] = thconfig,
        ["scale"] = scale,
        ["scaleGiven"] = scaleGiven,
        ["exports"] = new JsonArray([.. (exports ?? ["lox"]).Select(e => (JsonNode)JsonValue.Create(e)!)]),
        ["everyCommit"] = everyCommit,
    };

    /// <summary>Every file under <paramref name="directory"/>, as entries named by their path under it.</summary>
    public static IReadOnlyList<SnapshotEntry> Entries(string directory) =>
    [
        .. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(f => new SnapshotEntry(Path.GetRelativePath(directory, f).Replace('\\', '/'), File.ReadAllBytes(f)))
            .OrderBy(e => e.Name, StringComparer.Ordinal),
    ];

    public static async Task<string> WriteSnapshotAsync(string path, IEnumerable<SnapshotEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = File.Create(path);
        await using var writer = new TarWriter(file, TarEntryFormat.Pax);
        foreach (var entry in entries)
        {
            if (entry.LinkTo is { } target)
            {
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, entry.Name) { LinkName = target });
            }
            else
            {
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, entry.Name) { DataStream = new MemoryStream(entry.Bytes!) });
            }
        }

        return path;
    }

    public static async Task<InputsReadingOutcome> ReadAsync(
        string root, IEnumerable<SnapshotEntry> entries, JsonObject parameters, TherionInputsHooks? hooks = null, PipelineOptions? options = null)
    {
        var attempt = Guid.NewGuid();
        var folders = StepFolders.Create(Path.Combine(root, "work"), attempt);
        var snapshot = await WriteSnapshotAsync(Path.Combine(folders.Input, "source", "source.tar"), entries);
        var request = new StepRequest(
            StepContract.RequestSchema,
            attempt,
            Guid.NewGuid(),
            "inputs.main",
            PipelineSteps.TherionInputs,
            1,
            JsonSerializer.SerializeToElement(parameters),
            [new StepRequestInput("source", ArtefactKinds.GitSnapshot, "source.tar", new string('5', 64), new FileInfo(snapshot).Length)],
            [],
            600,
            null,
            new StepLimits(64L * 1024 * 1024, 64L * 1024 * 1024, StepContract.MaxOutputFiles),
            null);
        var log = new StringBuilder();
        var step = new TherionInputsStep(Options.Create(options ?? new PipelineOptions()), hooks);
        var context = new ApiStepContext(
            request, folders, new LogLines(log), new Progress<StepProgress>(), Guid.NewGuid(), Guid.NewGuid(), null, CancellationToken.None);
        var result = await step.ExecuteAsync(context, CancellationToken.None);
        var document = Path.Combine(folders.Output, TherionInputsStep.DocumentFile);
        return new InputsReadingOutcome(result, File.Exists(document) ? await File.ReadAllBytesAsync(document) : null, log.ToString());
    }

    private sealed class LogLines(StringBuilder text) : IStepLogSink
    {
        public void Write(int stream, string line)
        {
            lock (text)
            {
                text.Append(line);
            }
        }
    }
}
