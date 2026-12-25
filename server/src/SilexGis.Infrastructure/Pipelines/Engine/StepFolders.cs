// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>A file a step wrote, checked, copied into the store and ready to be recorded as an artefact.</summary>
/// <param name="Port">The output port.</param>
/// <param name="Kind">What it holds, from the port.</param>
/// <param name="Path">Its path relative to <c>out/</c>, in normal form.</param>
/// <param name="Sha256">The hash the engine computed while copying it.</param>
/// <param name="SizeBytes">The size the engine counted while copying it.</param>
/// <param name="OutputId">The output id the step gave it.</param>
public sealed record StoredOutput(string Port, string Kind, string Path, string Sha256, long SizeBytes, string? OutputId);

/// <summary>What checking a result's outputs gave: the outputs to record, or the first problem and nothing to record.</summary>
public sealed record OutputCheckResult(OutputCheck Check, IReadOnlyList<StoredOutput> Outputs);

/// <summary>Why an attempt's folders could not be made ready, with the code the step fails with.</summary>
public sealed class StepFolderException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// One attempt's folder and the trusted side's dealings with it: making it, giving the step its
/// inputs and its request, and reading back — without believing it — what the step says it wrote.
/// </summary>
/// <remarks>
/// <code>
/// &lt;attempt id, 32 hex&gt;/
///   ctl/request.json   written by the engine, last, by rename — the step only reads ctl/
///   ctl/cancel         written when the step should stop     — an empty file
///   in/&lt;port&gt;/&lt;path&gt;   the inputs, copied out of the store     — the step only reads in/
///   out/               everything the step writes; out/result.json last, by rename
///   parts/             files arriving from a build worker, until each is whole
///   work/              room a runner or step makes for itself; never read by the engine
/// </code>
/// Everything under <c>out/</c> is the step's, and a step may be hostile: a path that climbs, a link
/// planted as a file or as a directory on the way to one, a FIFO that blocks whoever opens it to
/// read. None of that is followed, opened for reading or copied.
/// </remarks>
public static class StepFolders
{
    /// <summary>The folders of an attempt, without making them.</summary>
    public static StepFolderPaths For(string workRoot, Guid attemptId)
    {
        var root = Path.Combine(Path.GetFullPath(workRoot), attemptId.ToString("N"));
        return new StepFolderPaths(
            root,
            Path.Combine(root, StepContract.ControlFolder),
            Path.Combine(root, StepContract.InputFolder),
            Path.Combine(root, StepContract.OutputFolder));
    }

    /// <summary>
    /// How far a step that runs out of process says it has got, from its <c>progress.json</c> — or a
    /// compile service's, beside a project it compiles in place. Null, silently, unless the file is
    /// an ordinary file reached through no link, at most <see cref="StepContract.MaxProgressBytes"/>,
    /// valid against its schema and naming <paramref name="attemptId"/>. A stage code that is not one
    /// of <see cref="StepProgressCodes.All"/> is dropped and the fraction kept; the words are the
    /// server's English for the code.
    /// </summary>
    public static StepProgress? ReadProgress(string path, Guid attemptId)
    {
        try
        {
            if (!UntrustedFiles.EntryExists(path) || UntrustedFiles.IsLink(path))
            {
                return null;
            }

            using var stream = UntrustedFiles.OpenRegularFile(path);
            if (stream is null || stream.Length > StepContract.MaxProgressBytes)
            {
                return null;
            }

            var buffer = new byte[StepContract.MaxProgressBytes + 1];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read > StepContract.MaxProgressBytes)
            {
                return null;
            }

            using var document = JsonDocument.Parse(buffer.AsMemory(0, read));
            if (PipelineSchemaValidation.Validate(PipelineSchemas.StepProgressV1, document.RootElement).Count > 0
                || StepContract.ParseProgress(document.RootElement.GetRawText()) is not { } file
                || file.AttemptId != attemptId)
            {
                return null;
            }

            var code = file.Code is { } said && StepProgressCodes.All.Contains(said, StringComparer.Ordinal) ? said : null;
            return new StepProgress(attemptId, file.Fraction, StepProgressCodes.Words(code), file.At, code);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The resource summary a step wrote itself into <c>out/resources.json</c>, marked as the step's;
    /// null when there is none, or it is not an ordinary file of at most
    /// <see cref="StepContract.MaxResourcesBytes"/> valid against the summary's schema. Informational
    /// only: a step can write whatever it likes there.
    /// </summary>
    public static StepResourceSummary? ReadResources(StepFolderPaths folders)
    {
        var path = Path.Combine(folders.Output, StepContract.ResourcesFile);
        try
        {
            if (!UntrustedFiles.EntryExists(path) || UntrustedFiles.IsLink(path))
            {
                return null;
            }

            using var stream = UntrustedFiles.OpenRegularFile(path);
            if (stream is null || stream.Length > StepContract.MaxResourcesBytes)
            {
                return null;
            }

            var buffer = new byte[StepContract.MaxResourcesBytes + 1];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read > StepContract.MaxResourcesBytes)
            {
                return null;
            }

            using var document = JsonDocument.Parse(buffer.AsMemory(0, read));
            return PipelineSchemaValidation.Validate(PipelineSchemas.StepResourcesV1, document.RootElement).Count == 0
                && StepContract.ParseResources(document.RootElement.GetRawText()) is { } summary
                ? summary with { Source = StepResourceSummary.SourceStep }
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Makes an attempt's folders, empty: whatever an earlier try left under the same name is removed first.</summary>
    public static StepFolderPaths Create(string workRoot, Guid attemptId)
    {
        var folders = For(workRoot, attemptId);
        Delete(folders);
        Directory.CreateDirectory(folders.Control);
        Directory.CreateDirectory(folders.Input);
        Directory.CreateDirectory(folders.Output);
        return folders;
    }

    /// <summary>
    /// Where a file arriving from another machine is written until it is whole: beside <c>out/</c>, so
    /// that no name an output may have can meet one, and on its disk, so that it is put in place by a
    /// rename. Made when the step is offered to other machines, and by nobody else.
    /// </summary>
    public static string PartsOf(StepFolderPaths folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return Path.Combine(folders.Root, "parts");
    }

    /// <summary>Writes <c>ctl/request.json</c> through a temporary name, so a step never reads half of it.</summary>
    public static async Task WriteRequestAsync(StepFolderPaths folders, StepRequest request, CancellationToken ct)
    {
        var final = Path.Combine(folders.Control, StepContract.RequestFile);
        var part = final + ".part";
        await File.WriteAllTextAsync(part, StepContract.ToJson(request), ct);
        File.Move(part, final, overwrite: true);
    }

    /// <summary>Leaves the cancel marker, <c>ctl/cancel</c>. Idempotent.</summary>
    public static void MarkCancelled(StepFolderPaths folders)
    {
        Directory.CreateDirectory(folders.Control);
        using var _ = new FileStream(Path.Combine(folders.Control, StepContract.CancelFile), FileMode.OpenOrCreate, FileAccess.Write);
    }

    /// <summary>Whether the cancel marker is there.</summary>
    public static bool IsCancelMarked(StepFolderPaths folders) =>
        File.Exists(Path.Combine(folders.Control, StepContract.CancelFile));

    /// <summary>Copies each input out of the store to <c>in/&lt;port&gt;/&lt;path&gt;</c>, checking its hash again.</summary>
    /// <exception cref="StepFolderException">An input is no longer stored (<c>pipeline.input_missing</c>), is not what its row says (<c>pipeline.artefact_mismatch</c>), or has a path not in normal form (<c>pipeline.input_refused</c>).</exception>
    public static async Task MaterialiseInputsAsync(
        StepFolderPaths folders, IReadOnlyList<StepRequestInput> inputs, PipelineArtefactStore store, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(store);
        foreach (var input in inputs)
        {
            if (PipelineDefinition.RelativePath(input.Path) != input.Path || PipelineDefinition.RelativePath(input.Port) != input.Port)
            {
                throw new StepFolderException(PipelineFailureSentences.InputRefused, "An input's path is not in normal form.");
            }

            var destination = Resolve(Path.Combine(folders.Input, input.Port), input.Path)
                ?? throw new StepFolderException(PipelineFailureSentences.InputRefused, "An input's path leaves the inputs folder.");
            try
            {
                await store.MaterialiseAsync(input.Sha256, input.SizeBytes, destination, ct);
            }
            catch (PipelineStoreException e)
            {
                throw new StepFolderException(e.Code, e.Message);
            }
        }
    }

    /// <summary>Refuses a folder with a link or a reparse point anywhere in it, at any depth.</summary>
    /// <exception cref="StepFolderException">A link was found (<c>pipeline.input_refused</c>).</exception>
    public static void AssertNoLinks(string directory)
    {
        if (FindLink(directory) is not null)
        {
            throw new StepFolderException(PipelineFailureSentences.InputRefused, "A link was found among the inputs.");
        }
    }

    /// <summary>
    /// The step's result: the runner's own when it holds one as an object, else <c>out/result.json</c>
    /// — at most a mebibyte, an ordinary file, valid against the result's schema, naming this attempt.
    /// </summary>
    public static async Task<(ResultReading Reading, StepResult? Result)> ReadResultAsync(
        StepFolderPaths folders, Guid attemptId, StepResult? inline, CancellationToken ct)
    {
        string json;
        if (inline is not null)
        {
            json = StepContract.ToJson(inline);
        }
        else
        {
            var path = Path.Combine(folders.Output, StepContract.ResultFile);
            if (!UntrustedFiles.EntryExists(path))
            {
                return (ResultReading.Missing, null);
            }

            if (UntrustedFiles.IsLink(path))
            {
                return (ResultReading.Unreadable, null);
            }

            await using var stream = UntrustedFiles.OpenRegularFile(path);
            if (stream is null || stream.Length > StepContract.MaxResultBytes)
            {
                return (ResultReading.Unreadable, null);
            }

            // Read to the bound and one byte past it, never to the end: the length checked at the
            // open is not a promise about what follows.
            var buffer = new byte[StepContract.MaxResultBytes + 1];
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
            if (read > StepContract.MaxResultBytes)
            {
                return (ResultReading.Unreadable, null);
            }

            using var reader = new StreamReader(new MemoryStream(buffer, 0, read));
            json = await reader.ReadToEndAsync(ct);
        }

        return Judge(json, attemptId);
    }

    /// <summary>
    /// Where an output of <paramref name="path"/> lies under <paramref name="root"/>, an attempt's
    /// <c>out/</c>, or why it may not lie there, as the end of a sentence about it: the one rule for
    /// the path of an output, whoever names it.
    /// </summary>
    /// <remarks>
    /// It looks at the path alone. Whether a file is there, whether a link lies on the way to it and
    /// whether the name is one the engine reads itself (<see cref="StepContract.IsEngineFile"/>) are
    /// asked by whoever reads or writes it.
    /// </remarks>
    public static (string? Full, string? Refusal) OutputPath(string root, string? path)
    {
        ArgumentNullException.ThrowIfNull(root);

        // The rule's one home decides the normal form; a path it would change is refused, not
        // rewritten, so the path checked is the path the step wrote.
        if (path is null || PipelineDefinition.RelativePath(path) != path || path == StepContract.ResultFile)
        {
            return (null, "has a path that is not in normal form");
        }

        return Resolve(Path.GetFullPath(root), path) is { } full ? (full, null) : (null, "is outside the outputs folder");
    }

    /// <summary>
    /// Checks every output a result names, in order, and copies each into the store; the first
    /// problem stops the check and nothing of the attempt is recorded.
    /// </summary>
    /// <remarks>
    /// Runs only once the step's process tree has ended (for an in-process step: once its call has
    /// returned) — while anything of the step still runs, <c>out/</c> can change under the check.
    /// Files in <c>out/</c> the result does not name are ignored. A blob already copied when a later
    /// output fails stays in the store until the collector finds nothing names it.
    /// </remarks>
    /// <param name="outDirectory">The attempt's <c>out/</c>.</param>
    /// <param name="result">The step's result, already read as valid.</param>
    /// <param name="outputPorts">The step's output ports, as its type declares them and its plan lists them.</param>
    /// <param name="limits">How much the step may write.</param>
    /// <param name="store">Where accepted outputs are copied.</param>
    /// <param name="ct">Stops the copying.</param>
    public static async Task<OutputCheckResult> CheckAndStoreAsync(
        string outDirectory,
        StepResult result,
        IReadOnlyList<StepPort> outputPorts,
        StepLimits limits,
        PipelineArtefactStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(outputPorts);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(store);
        var root = Path.GetFullPath(outDirectory);
        var stored = new List<StoredOutput>();
        var seen = new HashSet<(string, string)>();
        var perPort = new Dictionary<string, int>(StringComparer.Ordinal);
        long total = 0;

        foreach (var output in result.Outputs)
        {
            var port = outputPorts.FirstOrDefault(p => p.Name == output.Port);
            if (port is null)
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"An output is on '{Clip(output.Port)}', a port the step does not have.");
            }

            perPort[port.Name] = perPort.GetValueOrDefault(port.Name) + 1;
            if (!port.Many && perPort[port.Name] > 1)
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"More than one file is named on '{port.Name}', which takes one.");
            }

            var (full, refusal) = OutputPath(root, output.Path);
            if (full is null)
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"An output on '{port.Name}' {refusal}.");
            }

            if (!seen.Add((port.Name, output.Path)))
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"An output on '{port.Name}' is named twice.");
            }

            if (!UntrustedFiles.EntryExists(full))
            {
                return Refused(PipelineFailureSentences.ArtefactMismatch, $"An output on '{port.Name}' is not there.");
            }

            if (UntrustedFiles.LinkOnTheWay(root, full))
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"An output on '{port.Name}' is a link, or lies behind one.");
            }

            if (stored.Count + 1 > limits.MaxOutputFiles)
            {
                return Refused(PipelineFailureSentences.OutputTooLarge, $"The step names more than {limits.MaxOutputFiles} output files.");
            }

            await using var stream = UntrustedFiles.OpenRegularFile(full);
            if (stream is null)
            {
                return Refused(PipelineFailureSentences.OutputRefused, $"An output on '{port.Name}' is not an ordinary file.");
            }

            // The length at the open refuses early; the bound on the copy is what holds, and the
            // total counts the bytes stored.
            var length = stream.Length;
            if (length > limits.MaxOutputFileBytes)
            {
                return Refused(PipelineFailureSentences.OutputTooLarge, $"An output on '{port.Name}' is larger than one output may be.");
            }

            if (total + length > limits.MaxOutputBytes)
            {
                return Refused(PipelineFailureSentences.OutputTooLarge, "The step's outputs together are larger than allowed.");
            }

            StoredBlob blob;
            try
            {
                blob = await store.PutAsync(stream, Math.Min(limits.MaxOutputFileBytes, limits.MaxOutputBytes - total), ct);
            }
            catch (PipelineStoreException e)
            {
                return Refused(e.Code, $"An output on '{port.Name}' could not be stored.");
            }

            total += blob.SizeBytes;

            if (blob.SizeBytes != output.SizeBytes || blob.Sha256 != output.Sha256)
            {
                return Refused(PipelineFailureSentences.ArtefactMismatch, $"An output on '{port.Name}' is not the size or content the step said.");
            }

            stored.Add(new StoredOutput(port.Name, port.Kind, output.Path, blob.Sha256, blob.SizeBytes, output.OutputId));
        }

        var unwritten = outputPorts.FirstOrDefault(p => !p.Optional && !perPort.ContainsKey(p.Name));
        if (unwritten is not null)
        {
            return Refused(PipelineFailureSentences.ArtefactMismatch, $"The step wrote nothing on '{unwritten.Name}', which it must write.");
        }

        return new OutputCheckResult(OutputCheck.Good, stored);
    }

    /// <summary>
    /// Removes an attempt's folder and everything in it — links removed, never followed, and folders
    /// the step made unreadable opened up first; what still cannot be removed is said in the log and
    /// left for the sweep of old work folders.
    /// </summary>
    public static void Delete(StepFolderPaths folders, ILogger? logger = null)
    {
        if (!UntrustedFiles.DeleteTree(folders.Root))
        {
            logger?.LogWarning("The work folder {Folder} of a pipeline step could not be removed whole", folders.Root);
        }
    }

    private static (ResultReading, StepResult?) Judge(string json, Guid attemptId)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return (ResultReading.Unreadable, null);
        }

        using (document)
        {
            if (!PipelineSchemaValidation.IsValidResult(document.RootElement))
            {
                return (ResultReading.Unreadable, null);
            }
        }

        var result = StepContract.ParseResult(json);
        if (result is null)
        {
            return (ResultReading.Unreadable, null);
        }

        if (result.AttemptId != attemptId)
        {
            return (ResultReading.WrongAttempt, null);
        }

        if (result.Data is { } data && System.Text.Encoding.UTF8.GetByteCount(data.GetRawText()) > StepContract.MaxDataBytes)
        {
            return (ResultReading.Unreadable, null);
        }

        return (ResultReading.Valid, result);
    }

    /// <summary>The full path of <paramref name="relative"/>, a path with <c>/</c> separators, under <paramref name="root"/>; null when it resolves outside it.</summary>
    internal static string? ResolveUnder(string root, string relative) => Resolve(root, relative);

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="root"/>, or null when it resolves outside it.</summary>
    private static string? Resolve(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine([rootFull, .. relative.Split('/')]));
        return full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>The first link found in <paramref name="directory"/>, at any depth; links are not followed.</summary>
    private static string? FindLink(string directory)
    {
        var pending = new Stack<string>([directory]);
        while (pending.TryPop(out var current))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                if (UntrustedFiles.IsLink(entry))
                {
                    return entry;
                }

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
            }
        }

        return null;
    }

    private static OutputCheckResult Refused(string code, string problem) => new(new OutputCheck(code, problem), []);

    private static string Clip(string? text) =>
        text is null ? string.Empty : text.Length <= 40 ? text : text[..40];
}
