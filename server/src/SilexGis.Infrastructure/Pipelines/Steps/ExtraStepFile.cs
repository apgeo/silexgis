// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Steps;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>A stored file a step takes, and the relative path the step has it at.</summary>
internal sealed record GatheredFile(string Name, string Sha256, long SizeBytes);

/// <summary>What the steps a definition adds have in common: a target, the files they take, and the one file they make.</summary>
internal static class ExtraStepFile
{
    /// <summary>The folder that holds the files of earlier steps, beside the target's outputs.</summary>
    public const string StepsFolder = "steps/";

    private const string FilesPrefix = "files/";

    // The first moment a ZIP can write.
    private static readonly DateTimeOffset Written = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The target and the file's path as the planner wrote them; anything else refuses the step.</summary>
    public static (string Target, string File) Read(JsonElement parameters) =>
        parameters.ValueKind == JsonValueKind.Object
        && parameters.TryGetProperty("target", out var target) && target.GetString() is { } id
        && parameters.TryGetProperty("file", out var file) && file.GetString() is { } path
        && ExtraSteps.IsStepFile(path) && PipelineDefinition.RelativePath(path) == path
            ? (id, path)
            : throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The step's parameters are not what its plan gives it.");

    /// <summary>
    /// The files the step takes, in the order of their names: the outputs of its target it asks for,
    /// each at the path its compile wrote it to, and the files of the earlier steps it names, in a
    /// folder of their own. An output the build did not make is left out and said so in the log.
    /// </summary>
    public static async Task<IReadOnlyList<GatheredFile>> GatherAsync(
        SilexGisDbContext db, ApiStepContext context, string target, long maxBytes, CancellationToken ct)
    {
        var asked = context.Request.Parameters.TryGetProperty("outputs", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Select(i => i.GetString()!).ToList()
            : null;
        var compile = PipelinePlanner.CompileStepPrefix + target;
        var made = await (
                from artefact in db.PipelineArtefacts.AsNoTracking()
                join step in db.PipelineStepRuns.AsNoTracking() on artefact.PipelineStepRunId equals step.Id
                where step.PipelineRunId == context.Request.RunId && step.StepId == compile && artefact.Port == "outputs"
                select artefact)
            .ToListAsync(ct);
        foreach (var missing in (asked ?? []).Where(id => made.All(a => a.OutputId != id)))
        {
            context.Log.Write(StepLogStreams.Engine, $"The build did not make the output {missing}; the step runs without it.\n");
        }

        var files = made
            .Where(a => asked is null || (a.OutputId is { } id && asked.Contains(id)))
            .Select(a => new GatheredFile(NameOf(a), a.Sha256, a.SizeBytes))
            .Concat(context.Request.Inputs.Where(i => i.Port == "files").Select(i => new GatheredFile(StepsFolder + Path.GetFileName(i.Path), i.Sha256, i.SizeBytes)))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

        // Two names that differ only in case are one file on many of the machines that open it.
        if (files.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() != files.Count
            || files.Any(f => !PipelineArtefactStore.IsBlobName(f.Sha256)))
        {
            throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "Two files the step takes have one name.");
        }

        return files.Sum(f => f.SizeBytes) <= maxBytes
            ? files
            : throw new ApiStepRefusal(PipelineFailureSentences.OutputTooLarge, "The files the step takes are too large for one step.");
    }

    /// <summary>
    /// Writes a ZIP of <paramref name="files"/> as they come. The same files give the same bytes:
    /// every entry bears one fixed date.
    /// </summary>
    public static async Task ZipAsync(Stream output, IEnumerable<(string Name, Func<Stream> Open)> files, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        foreach (var (name, open) in files)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            entry.LastWriteTime = Written;
            await using var into = await entry.OpenAsync(ct);
            await using var from = open();
            await from.CopyToAsync(into, ct);
        }
    }

    /// <summary>Writes the step's one file and answers its result, the file named by the step's own id.</summary>
    public static async Task<StepResult> WriteAsync(ApiStepContext context, string file, Func<Stream, Task> write, CancellationToken ct)
    {
        var path = Path.Combine([context.Folders.Output, .. file.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await write(output);
        await output.FlushAsync(ct);
        output.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(output, ct));
        return new StepResult(
            StepContract.ResultSchema,
            context.Request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [new StepResultOutput("file", file, hash, output.Length, Path.GetFileNameWithoutExtension(file))],
            null,
            null);
    }

    /// <summary>Where an output is among the step's files: the path its compile wrote it to, never one that climbs out of the folder it is put in.</summary>
    private static string NameOf(PipelineArtefact output) =>
        output.Path.StartsWith(FilesPrefix, StringComparison.Ordinal)
        && PipelineDefinition.RelativePath(output.Path) == output.Path
        && !output.Path[FilesPrefix.Length..].StartsWith(StepsFolder, StringComparison.OrdinalIgnoreCase)
            ? output.Path[FilesPrefix.Length..]
            : throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "An output of the compile is not where a compile writes its outputs.");
}
