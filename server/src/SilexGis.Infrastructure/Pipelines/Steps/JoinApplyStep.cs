// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>join.apply@1</c>: writes the commit's snapshot again with a join's changed files in it.
/// </summary>
/// <remarks>
/// The files are taken only when they are the ones the build was asked for, by the hash of the whole
/// set, and each is put only over the very file it was made from, by that file's hash: applied to
/// anything else they would take somebody's later change back. The same commit and the same files make
/// the same bytes. Its log says how many files, and names none: a build's log is read by people who
/// may read the repository, and the survey joined is not in it yet.
/// Whether the join may still be made is asked here once more: this is the moment the survey enters a
/// build that others see, and the build may have waited long for its turn.
/// </remarks>
public sealed class JoinApplyStep(PipelineJoinFolders folders, PipelineJoinRights rights) : IApiStep
{
    public string Type => PipelineSteps.JoinApply;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var request = context.Request;
        if (request.Parameters.ValueKind != JsonValueKind.Object
            || !request.Parameters.TryGetProperty("join", out var named) || !named.TryGetGuid(out var joinId)
            || !request.Parameters.TryGetProperty("changeSet", out var hash) || hash.GetString() is not { } wanted)
        {
            throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The join's parameters could not be read.");
        }

        var given = request.Inputs.SingleOrDefault(i => i.Port == "source")
            ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The join was not given one snapshot.");
        var snapshot = StepFolders.ResolveUnder(Path.Combine(context.Folders.Input, given.Port), given.Path)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The snapshot's path leaves the inputs folder.");

        if (!await rights.StillAllowedAsync(joinId, token))
        {
            return Failed(context, PipelineFailureSentences.JoinGone);
        }

        await using var set = await JoinChangeSet.OpenAsync(folders.ChangePath(joinId), wanted, token);
        if (set is null)
        {
            return Failed(context, PipelineFailureSentences.JoinGone);
        }

        // A set is held to its size when it is made, so its files are held in memory here.
        var changes = new Dictionary<string, (JoinChangedPath Change, byte[] Content)>(StringComparer.Ordinal);
        try
        {
            await JoinChangeSet.ReadAsync(
                set,
                patch: null,
                async (change, content) =>
                {
                    using var bytes = new MemoryStream();
                    await content.CopyToAsync(bytes, token);
                    changes.Add(change.Path, (change, bytes.ToArray()));
                },
                token);
        }
        catch (PipelineStoreException e)
        {
            return Failed(context, e.Code);
        }

        var output = Path.Combine(context.Folders.Output, GitFetchStep.SnapshotFile);
        if (changes.Values.Any(c => JoinChangeSet.Hash(c.Content) != c.Change.After) || !await WriteAsync(snapshot, output, changes, token))
        {
            return Failed(context, PipelineFailureSentences.JoinDoesNotFit);
        }

        context.Log.Write(
            StepLogStreams.Engine,
            $"A join was put into the commit: {changes.Values.Count(c => !c.Change.New)} files changed, {changes.Values.Count(c => c.Change.New)} added.\n");
        await using var written = File.OpenRead(output);
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(written, token));
        return new StepResult(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [new StepResultOutput("source", GitFetchStep.SnapshotFile, digest, written.Length)],
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["changed"] = changes.Count }, JsonSerializerOptions.Web));
    }

    /// <summary>Copies the snapshot with the changed files in place of its own; false when one of them does not fit it.</summary>
    private static async Task<bool> WriteAsync(
        string snapshot, string output, Dictionary<string, (JoinChangedPath Change, byte[] Content)> changes, CancellationToken ct)
    {
        var left = new HashSet<string>(changes.Keys, StringComparer.Ordinal);
        var time = DateTimeOffset.UnixEpoch;
        await using var source = File.OpenRead(snapshot);
        await using var target = new FileStream(output, FileMode.Create, FileAccess.Write);
        await using var reader = new TarReader(source);
        await using var writer = new TarWriter(target, TarEntryFormat.Gnu);
        while (await reader.GetNextEntryAsync(copyData: false, ct) is { } entry)
        {
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
            {
                continue;
            }

            time = entry.ModificationTime;
            var content = entry.DataStream;
            if (SurveyProjectTar.SafeName(entry.Name) is { } name && changes.TryGetValue(name, out var change))
            {
                if (change.Change.New || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    || Convert.ToHexStringLower(content is null ? SHA256.HashData([]) : await SHA256.HashDataAsync(content, ct)) != change.Change.Before)
                {
                    return false;
                }

                content = new MemoryStream(change.Content);
                left.Remove(name);
            }

            var copy = Entry(entry.EntryType is TarEntryType.V7RegularFile ? TarEntryType.RegularFile : entry.EntryType, entry.Name, time, content);
            copy.Mode = entry.Mode;
            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
            {
                copy.LinkName = entry.LinkName;
            }

            await writer.WriteEntryAsync(copy, ct);
        }

        foreach (var path in left.Order(StringComparer.Ordinal))
        {
            if (!changes[path].Change.New)
            {
                return false;
            }

            await writer.WriteEntryAsync(Entry(TarEntryType.RegularFile, path, time, new MemoryStream(changes[path].Content)), ct);
        }

        return true;
    }

    /// <summary>An entry of a form whose bytes depend on nothing but what it is given; a long name is kept whole in it.</summary>
    private static GnuTarEntry Entry(TarEntryType type, string name, DateTimeOffset time, Stream? content)
    {
        var entry = new GnuTarEntry(type, name)
        {
            ModificationTime = time,
            AccessTime = DateTimeOffset.UnixEpoch,
            ChangeTime = DateTimeOffset.UnixEpoch,
        };
        if (type == TarEntryType.RegularFile)
        {
            entry.DataStream = content;
        }

        return entry;
    }

    private static StepResult Failed(ApiStepContext context, string code)
    {
        context.Log.Write(StepLogStreams.Engine, PipelineFailureSentences.For(code) + "\n");
        return new StepResult(StepContract.ResultSchema, context.Request.AttemptId, StepContract.StatusFailed, code, null, [], null, null);
    }
}
