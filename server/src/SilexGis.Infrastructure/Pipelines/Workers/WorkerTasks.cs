// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>What a call about tasks is answered: a value, or a code of the protocol that says why there is none.</summary>
/// <param name="Value">The answer; null when the call was refused, or a claim found nothing.</param>
/// <param name="Refused">Why not, as a code of <see cref="WorkerProtocol"/>.</param>
/// <param name="Detail">The same for a person who reads the worker's log.</param>
public sealed record WorkerAnswer<T>(T? Value, string? Refused = null, string? Detail = null)
    where T : class
{
    internal static WorkerAnswer<T> Refuse(string code, string? detail = null) => new(null, code, detail);
}

/// <summary>What a worker reported of a step it held, as the task's row keeps it until the engine reads it.</summary>
/// <param name="ExitCode">The step's exit code; of no meaning when it gave the step up.</param>
/// <param name="TimedOut">Its runner stopped the step for time.</param>
/// <param name="WallSeconds">How long the step ran.</param>
/// <param name="Resources">What its runner measured, held to the step contract's schema.</param>
/// <param name="GaveUp">Why it gave the step up, one of the protocol's reasons; null for a step that ended.</param>
/// <param name="Code">The code it gave with that.</param>
public sealed record WorkerOutcome(
    int ExitCode, bool TimedOut, double WallSeconds, JsonElement? Resources = null, string? GaveUp = null, string? Code = null);

/// <summary>
/// The steps offered to build workers, as the workers' calls act on them: claiming one, downloading
/// what it reads, keeping its lease, putting what it wrote into the attempt's folder, and saying how
/// it ended.
/// </summary>
/// <remarks>
/// <para>
/// Nothing a worker sends is acted on without a look, in the statement or the transaction that acts,
/// at whether it holds the task now (<see cref="WorkerTasksSql"/>).
/// </para>
/// <para>
/// <b>No transfer holds a lock, a transaction or a connection.</b> An upload reserves its room in one
/// statement, is written beside the outputs, and is renamed into place behind a lock held for the
/// length of the rename: a sign of life is never kept waiting by a transfer of the same task, and one
/// that ends after the task was closed puts nothing into its folder.
/// </para>
/// </remarks>
public sealed class WorkerTasks(
    SilexGisDbContext db,
    WorkerRegistry registry,
    WorkerTrust trust,
    WorkerDownloads downloads,
    WorkerStepSinks sinks,
    WorkerHeldClaims claims,
    PipelineArtefactStore store,
    IOptions<PipelineWorkerOptions> options,
    IOptions<PipelineOptions> pipeline,
    IOptions<FilesOptions> files,
    TimeProvider clock,
    ILogger<WorkerTasks> logger)
{
    /// <summary>The most offered tasks one look of a claim asks about, the oldest first.</summary>
    public const int TasksLookedAt = 20;

    /// <summary>The most offered tasks counted for a launcher.</summary>
    public const int TasksCounted = 50;

    /// <summary>
    /// The most times one input of a task is served. A worker asks for each once, and again after a
    /// transfer that broke; every time is an entry on record that is kept for good, so a machine that
    /// asks without end is stopped.
    /// </summary>
    public const int MaxDownloadsOfInput = 20;

    /// <summary>The longest one name in a path may be, in bytes: what every file system in use takes.</summary>
    private const int MaxNameBytes = 255;

    private const int BufferSize = 81920;

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

    private TimeSpan Lease => TimeSpan.FromSeconds(options.Value.LeaseSeconds);

    // ---- claiming ----------------------------------------------------------------------------

    /// <summary>
    /// The oldest offered task the worker may have, leased to it; an answer with neither value nor
    /// refusal when there is none within <paramref name="waitSeconds"/>, or as long as this server
    /// holds a claim. Nothing in the answer says whether something was kept from it.
    /// </summary>
    /// <remarks>
    /// The worker is read again at each look and judged as it is then; the rights of the account that
    /// answers for it are read once, at the call's start, unless the worker is given another account
    /// meanwhile. What it announces with this call is what counts, not what another process of the
    /// same worker said since. A worker has at most <see cref="WorkerHeldClaims.Most"/> claims held
    /// open; one more is answered at once, with nothing.
    /// </remarks>
    public async Task<WorkerAnswer<WorkerTaskOffer>> ClaimAsync(
        PipelineWorker worker, WorkerAnnouncement announcement, int waitSeconds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        await registry.CheckedInAsync(worker, announcement, ct);
        var caller = new Caller(worker, worker.Announcement, null, null);
        caller = caller with { Operator = await trust.OperatorAsync(worker, ct), OperatorFor = worker.OperatorUserId };
        var hold = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, options.Value.ClaimHoldSeconds));
        using var held = hold > TimeSpan.Zero ? claims.TryHold(worker.Id) : null;
        if (hold > TimeSpan.Zero && held is null)
        {
            return new WorkerAnswer<WorkerTaskOffer>(null);
        }

        var started = clock.GetTimestamp();
        while (true)
        {
            var left = new Dictionary<WorkerRefusal, int>();
            var (known, offer) = await LookAsync(caller, left, ct);
            if (known is null)
            {
                return WorkerAnswer<WorkerTaskOffer>.Refuse(WorkerProtocol.Unauthorized);
            }

            caller = known;
            if (offer is not null || clock.GetElapsedTime(started) >= hold)
            {
                await registry.NotOfferedAsync(
                    worker, [.. left.OrderBy(r => r.Key).Select(r => new WorkerNotOffered(WorkerRefusals.Code(r.Key)!, r.Value))], ct);
                await LetGoAsync();
                return new WorkerAnswer<WorkerTaskOffer>(offer);
            }

            await LetGoAsync();
            await Task.Delay(LookEvery, clock, ct);
            await registry.SeenAsync(worker, ct);
        }
    }

    /// <summary>
    /// How many offered tasks the worker could claim now, for each capability it is let have; that it
    /// holds as many as it may hides none of them.
    /// </summary>
    public async Task<IReadOnlyList<WorkerWaiting>> WaitingAsync(PipelineWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        await registry.SeenAsync(worker, ct);
        var operatorNow = await trust.OperatorAsync(worker, ct);
        var waiting = worker.Capabilities.Distinct(StringComparer.Ordinal).ToDictionary(c => c, _ => 0, StringComparer.Ordinal);
        foreach (var task in await OfferedAsync(worker, TasksCounted, ct))
        {
            if ((await trust.MayReceiveAsync(worker, operatorNow, WorkerDownloads.FactsOf(task), ct)).Refusal == WorkerRefusal.None)
            {
                waiting[task.Capability]++;
            }
        }

        return [.. waiting.Select(w => new WorkerWaiting(w.Key, w.Value))];
    }

    /// <summary>The worker a claim is judged for, as it was last read, with this call's announcement.</summary>
    private sealed record Caller(PipelineWorker Worker, string? Announcement, WorkerOperator? Operator, Guid? OperatorFor);

    /// <summary>The caller as its row is now; null when its token opens nothing any more.</summary>
    private async Task<Caller?> ReadAgainAsync(Caller caller, CancellationToken ct)
    {
        if (await registry.CurrentAsync(caller.Worker, ct) is not { } worker)
        {
            return null;
        }

        worker.Announcement = caller.Announcement;
        return worker.OperatorUserId == caller.OperatorFor
            ? caller with { Worker = worker }
            : caller with { Worker = worker, Operator = await trust.OperatorAsync(worker, ct), OperatorFor = worker.OperatorUserId };
    }

    /// <summary>One look for a task; the tasks left for others are counted into <paramref name="left"/> by reason.</summary>
    private async Task<(Caller? Caller, WorkerTaskOffer? Offer)> LookAsync(
        Caller before, Dictionary<WorkerRefusal, int> left, CancellationToken ct)
    {
        if (await ReadAgainAsync(before, ct) is not { } caller)
        {
            return (null, null);
        }

        var offered = await OfferedAsync(caller.Worker, TasksLookedAt, ct);
        if (offered.Count == 0)
        {
            return (caller, null);
        }

        var busy = await IsBusyAsync(caller.Worker, ct);
        foreach (var task in offered)
        {
            var refusal = (await trust.MayReceiveAsync(caller.Worker, caller.Operator, WorkerDownloads.FactsOf(task), ct)).Refusal;
            if (refusal == WorkerRefusal.None && busy)
            {
                refusal = WorkerRefusal.Busy;
            }

            if (refusal == WorkerRefusal.None)
            {
                WorkerTaskOffer? offer;
                (var after, refusal, offer) = await TakeAsync(caller, task, ct);
                if (after is null || offer is not null)
                {
                    return (after, offer);
                }

                caller = after;
                busy = refusal == WorkerRefusal.Busy;
            }

            if (refusal != WorkerRefusal.None)
            {
                left[refusal] = left.GetValueOrDefault(refusal) + 1;
            }
        }

        return (caller, null);
    }

    /// <summary>
    /// Leases one task, in one transaction behind the worker's row. The lock is the one every act on
    /// the worker takes: a withdrawal closes what the worker holds, so a lease is either seen by it or
    /// not given. Everything is asked again behind it. Neither offer nor refusal: somebody else has it.
    /// </summary>
    private async Task<(Caller? Caller, WorkerRefusal Refusal, WorkerTaskOffer? Offer)> TakeAsync(
        Caller before, PipelineWorkerTask task, CancellationToken ct)
    {
        if (await RequestAsync(task, ct) is not { } request)
        {
            return (before, WorkerRefusal.None, null);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await WorkerTasksSql.LockWorkerAsync(db, before.Worker.Id, ct) || await ReadAgainAsync(before, ct) is not { } caller)
        {
            return (null, WorkerRefusal.None, null);
        }

        if (await IsBusyAsync(caller.Worker, ct))
        {
            return (caller, WorkerRefusal.Busy, null);
        }

        var verdict = await trust.MayReceiveAsync(caller.Worker, caller.Operator, WorkerDownloads.FactsOf(task), ct);
        if (verdict.Refusal != WorkerRefusal.None)
        {
            return (caller, verdict.Refusal, null);
        }

        var (lease, hash) = WorkerTokens.MintLease();
        if (!await WorkerTasksSql.LeaseAsync(
            db, task.Id, caller.Worker.Id, hash, Lease, verdict.Build!.Caves.Any(c => c.Protected), ct))
        {
            return (caller, WorkerRefusal.None, null);
        }

        await transaction.CommitAsync(ct);
        logger.LogInformation("Build worker {Worker} took step {StepRunId}", caller.Worker.Name, task.StepRunId);

        // Its first word of its own comes with its first sign of life, seconds from now. Until then the step
        // would go on saying that it waits for a worker, though fetching is the first thing every worker does.
        sinks.Report(new StepProgress(
            task.AttemptId, null, StepProgressCodes.Words(StepProgressCodes.WorkerFetching), clock.GetUtcNow(), StepProgressCodes.WorkerFetching));
        return (caller, WorkerRefusal.None, new WorkerTaskOffer(
            task.Id, lease, options.Value.LeaseSeconds, options.Value.HeartbeatSeconds, task.Capability, task.StepType,
            request, InputsOf(task))
        {
            TraceParent = await db.PipelineRuns.AsNoTracking().Where(r => r.Id == task.RunId).Select(r => r.TraceParent).FirstOrDefaultAsync(ct),
        });
    }

    private async Task<IReadOnlyList<PipelineWorkerTask>> OfferedAsync(PipelineWorker worker, int most, CancellationToken ct)
    {
        var capabilities = worker.Capabilities;
        return await db.PipelineWorkerTasks.AsNoTracking()
            .Where(t => t.State == PipelineWorkerTaskState.Offered && t.CancelRequestedAt == null && capabilities.Contains(t.Capability))
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Take(most)
            .ToListAsync(ct);
    }

    private async Task<bool> IsBusyAsync(PipelineWorker worker, CancellationToken ct) =>
        await db.PipelineWorkerTasks.CountAsync(t => t.WorkerId == worker.Id && t.State == PipelineWorkerTaskState.Claimed, ct)
            >= worker.MaxConcurrent;

    /// <summary>The step's request as the engine wrote it; null when it is not there, the attempt being over.</summary>
    private async Task<JsonElement?> RequestAsync(PipelineWorkerTask task, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(FoldersOf(task).Control, StepContract.RequestFile), ct));
            return document.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogInformation(e, "Step {StepRunId} is on offer and its request cannot be read; it is offered to nobody", task.StepRunId);
            return null;
        }
    }

    /// <summary>The files a task's holder may download.</summary>
    public static IReadOnlyList<WorkerTaskInput> InputsOf(PipelineWorkerTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return [.. (JsonSerializer.Deserialize<List<StepRequestInput>>(task.Inputs, JsonSerializerOptions.Web) ?? []).Select(WorkerTaskInput.For)];
    }

    /// <summary>What <see cref="InputsOf"/> reads.</summary>
    public static string WriteInputs(IReadOnlyList<StepRequestInput> inputs) => JsonSerializer.Serialize(inputs, JsonSerializerOptions.Web);

    // ---- while a task is held ----------------------------------------------------------------

    /// <summary>
    /// One input of a held task, opened to be sent whole. The worker is asked about again, as it and
    /// the build are now, and what it is about to be sent is on record before this answers. One that
    /// may not have it any more loses the task; one that asks for the same input more than
    /// <see cref="MaxDownloadsOfInput"/> times is refused it.
    /// </summary>
    public async Task<WorkerAnswer<Stream>> OpenInputAsync(
        PipelineWorker worker, Guid taskId, string? lease, string sha256, CancellationToken ct)
    {
        var (task, hold, refused) = await FindAsync<Stream>(worker, taskId, lease, ct);
        if (refused is not null)
        {
            return refused;
        }

        if (InputsOf(task!).FirstOrDefault(i => i.Sha256 == sha256) is not { } input)
        {
            return WorkerAnswer<Stream>.Refuse(WorkerProtocol.InputNotListed);
        }

        // Opened first: a file that cannot be sent is not put on record as one that was.
        Stream? content = null;
        try
        {
            content = store.OpenRead(input.Sha256);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            logger.LogWarning("An input of step {StepRunId} is not stored any more", task!.StepRunId);
            return WorkerAnswer<Stream>.Refuse(WorkerProtocol.InputNotListed, "The file is not stored any more.");
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await WorkerTasksSql.DownloadAsync(db, hold!, input.Sha256, ct) is not { } times)
            {
                return WorkerAnswer<Stream>.Refuse(WorkerProtocol.NotHeld);
            }

            if (times > MaxDownloadsOfInput)
            {
                return WorkerAnswer<Stream>.Refuse(
                    WorkerProtocol.InputNotListed, $"The file was served {MaxDownloadsOfInput} times for this task and is not served again.");
            }

            if (await registry.CurrentAsync(worker, ct) is not { } now)
            {
                return WorkerAnswer<Stream>.Refuse(WorkerProtocol.Unauthorized);
            }

            if (await downloads.ServeAsync(now, task!, input, ct) is var refusal and not WorkerRefusal.None)
            {
                await WorkerTasksSql.CloseAsync(db, taskId, WorkerTaskClosings.Withdrawn, ct);
                await transaction.CommitAsync(ct);
                logger.LogInformation(
                    "Build worker {Worker} may not have step {StepRunId} any more ({Reason}); it is taken back",
                    now.Name, task!.StepRunId, WorkerRefusals.Code(refusal));
                return WorkerAnswer<Stream>.Refuse(WorkerProtocol.NotHeld);
            }

            await transaction.CommitAsync(ct);
            var served = content;
            content = null;
            return new WorkerAnswer<Stream>(served);
        }
        finally
        {
            if (content is not null)
            {
                await content.DisposeAsync();
            }
        }
    }

    /// <summary>A sign of life: the lease starts again, and what the worker says of the step goes where the step's own words go.</summary>
    public async Task<WorkerAnswer<WorkerHeartbeatAnswer>> HeartbeatAsync(
        PipelineWorker worker, Guid taskId, string? lease, WorkerHeartbeat heartbeat, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        var (task, hold, refused) = await FindAsync<WorkerHeartbeatAnswer>(worker, taskId, lease, ct);
        if (refused is not null)
        {
            return refused;
        }

        var piece = heartbeat.Log;
        if (await WorkerTasksSql.RenewAsync(db, hold!, Lease, piece?.Offset ?? 0, piece?.ByteCount ?? 0, ct) is not { } renewed)
        {
            return WorkerAnswer<WorkerHeartbeatAnswer>.Refuse(WorkerProtocol.NotHeld);
        }

        await registry.SeenAsync(worker, ct);
        if (piece is not null)
        {
            Tell(task!.AttemptId, piece, renewed.LogBytesBefore);
        }

        if (heartbeat.Progress is { } progress)
        {
            var code = StepProgressCodes.IsKnown(progress.Code) ? progress.Code : null;
            sinks.Report(new StepProgress(task!.AttemptId, progress.Fraction, StepProgressCodes.Words(code), clock.GetUtcNow(), code));
        }

        return new WorkerAnswer<WorkerHeartbeatAnswer>(renewed.Cancelled
            ? new WorkerHeartbeatAnswer(WorkerProtocol.Version, WorkerProtocol.ActionCancel, WorkerProtocol.ReasonCancelled)
            : new WorkerHeartbeatAnswer(
                WorkerProtocol.Version, WorkerProtocol.ActionContinue, LeaseSeconds: options.Value.LeaseSeconds, LogBytes: renewed.LogBytes));
    }

    /// <summary>
    /// Writes a piece of a worker's log into the step's, but for what of it has arrived before; one
    /// that starts after the end of what has arrived is taken, with a line that says so.
    /// </summary>
    private void Tell(Guid attemptId, WorkerLogPiece piece, long arrived)
    {
        if (piece.Offset > arrived)
        {
            sinks.Write(attemptId, StepLogStreams.Engine, "Part of the worker's log did not arrive.\n");
        }

        var known = Math.Max(0, arrived - piece.Offset);
        foreach (var part in piece.Parts)
        {
            var length = Encoding.UTF8.GetByteCount(part.Text);
            if (known >= length)
            {
                known -= length;
                continue;
            }

            sinks.Write(
                attemptId,
                part.Stream == WorkerProtocol.StreamTool ? StepLogStreams.Tool : StepLogStreams.Engine,
                known == 0 ? part.Text : After(part.Text, (int)known));
            known = 0;
        }
    }

    /// <summary>The text after its first <paramref name="bytes"/> bytes of UTF-8, from the next whole character on.</summary>
    private static string After(string text, int bytes)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        while (bytes < utf8.Length && (utf8[bytes] & 0xC0) == 0x80)
        {
            bytes++;
        }

        return Encoding.UTF8.GetString(utf8, bytes, utf8.Length - bytes);
    }

    // ---- what the step wrote -----------------------------------------------------------------

    /// <summary>Whether a path may be uploaded to, whoever asks: null when it may, else why not.</summary>
    public static string? OutputRefusal(string? path)
    {
        // The root does not matter to the answer, only that the path stays under it.
        if (StepFolders.OutputPath(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), path).Refusal is { } refusal)
        {
            return "The output " + refusal + ".";
        }

        return StepContract.IsEngineFile(path!) ? "The output has a name the server reads itself."
            : path!.Split('/').Any(n => Encoding.UTF8.GetByteCount(n) > MaxNameBytes) ? "The output has a name too long for a file."
            : null;
    }

    /// <summary>
    /// Takes one output file of a held task: room is reserved for it, it is written beside the
    /// outputs with no lock held, and it is renamed into place behind a short one, if the task is
    /// still held then. A path sent again is replaced.
    /// </summary>
    /// <param name="worker">The worker that sends it.</param>
    /// <param name="taskId">The task.</param>
    /// <param name="lease">The lease's secret, as the call carries it.</param>
    /// <param name="path">Where it goes under the step's outputs.</param>
    /// <param name="sha256">Its hash, lower-case hex.</param>
    /// <param name="length">Its size, as declared.</param>
    /// <param name="body">Its bytes.</param>
    /// <param name="ct">Cancelled when the caller has gone.</param>
    public async Task<WorkerAnswer<WorkerOutputAnswer>> PutOutputAsync(
        PipelineWorker worker, Guid taskId, string? lease, string? path, string sha256, long length, Stream body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        var (task, hold, refused) = await FindAsync<WorkerOutputAnswer>(worker, taskId, lease, ct);
        if (refused is not null)
        {
            return refused;
        }

        if (OutputRefusal(path) is { } bad)
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.OutputRefused, bad);
        }

        if (!await WorkerTasksSql.ReserveAsync(db, hold!, path!, length, ct))
        {
            return await WhyNoRoomAsync(worker, hold!, path!, length, ct);
        }

        // From here on the reservation is given back, by the rename's own statement or below. The
        // connection is not kept for a transfer that may last minutes.
        var folders = FoldersOf(task!);
        var part = Path.Combine(StepFolders.PartsOf(folders), Guid.NewGuid().ToString("N"));
        var placed = false;
        try
        {
            await LetGoAsync();
            if (!await ReceiveAsync(body, part, length, sha256, ct))
            {
                return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.ChecksumMismatch, "What arrived is not what the headers said.");
            }

            var answer = await PlaceAsync(folders, hold!, part, path!, sha256, length, ct);
            placed = answer.Value is not null;
            return answer;
        }
        catch (DirectoryNotFoundException)
        {
            // The attempt's folder is gone, and the task with it.
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.NotHeld);
        }
        finally
        {
            if (!placed)
            {
                TryDelete(part);

                // Also for a caller that has gone: nobody else gives it back.
                await WorkerTasksSql.ReleaseAsync(db, taskId, length, CancellationToken.None);
            }
        }
    }

    /// <summary>Why an upload was not let in, read once after the statement that would not have it.</summary>
    private async Task<WorkerAnswer<WorkerOutputAnswer>> WhyNoRoomAsync(
        PipelineWorker worker, WorkerHold hold, string path, long length, CancellationToken ct)
    {
        var (task, _, refused) = await FindAsync<WorkerOutputAnswer>(worker, hold.TaskId, hold.LeaseHash, ct);
        if (refused is not null)
        {
            return refused;
        }

        if (!await IsHeldAsync(hold, ct))
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.NotHeld);
        }

        using var outputs = JsonDocument.Parse(task!.Outputs);
        var replaces = outputs.RootElement.TryGetProperty(path, out var there);
        if (task.OutputBytes - (replaces ? there.GetInt64() : 0) + task.ReservedBytes + length > task.MaxOutputBytes)
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(
                WorkerProtocol.OutputTooLarge, $"The step's outputs may be {task.MaxOutputBytes} bytes together.");
        }

        // Neither: the room came free between the statement and this look, and the upload is worth sending again.
        return task.UploadsOpen < WorkerProtocol.MaxOpenUploads
            && task.OutputFiles + task.UploadsOpen + (replaces ? 0 : 1) > task.MaxOutputFiles
                ? WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.TooManyOutputs, $"The step may write {task.MaxOutputFiles} files.")
                : WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.TooManyUploads);
    }

    private async Task<bool> IsHeldAsync(WorkerHold hold, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        return await WorkerTasksSql.HoldAsync(db, hold, ct) is not null;
    }

    /// <summary>Writes a body to a new file; false when it is not as long as it said, or not the content it said.</summary>
    private static async Task<bool> ReceiveAsync(Stream body, string part, long length, string sha256, CancellationToken ct)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long size = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                size += read;
                if (size > length)
                {
                    return false;
                }

                hasher.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            return size == length && Convert.ToHexStringLower(hasher.GetHashAndReset()) == sha256;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Renames a file that arrived whole into the step's outputs, behind the task's lock and only if it is still held.</summary>
    private async Task<WorkerAnswer<WorkerOutputAnswer>> PlaceAsync(
        StepFolderPaths folders, WorkerHold hold, string part, string path, string sha256, long length, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await WorkerTasksSql.HoldAsync(db, hold, ct) is not { } there)
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.NotHeld);
        }

        var full = StepFolders.OutputPath(folders.Output, path).Full!;
        if (there.Any(p => path.StartsWith(p + "/", StringComparison.Ordinal) || p.StartsWith(path + "/", StringComparison.Ordinal))
            || UntrustedFiles.LinkOnTheWay(Path.GetFullPath(folders.Output), full))
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(
                WorkerProtocol.OutputRefused, "The output's path goes through a file, or is a folder's.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.Move(part, full, overwrite: true);
        }
        catch (PathTooLongException)
        {
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.OutputRefused, "The output's path is too long for a file.");
        }
        catch (Exception e) when (IsOfThePath(e))
        {
            logger.LogWarning(e, "An output of step {StepRunId} could not be put in place", hold.TaskId);
            return WorkerAnswer<WorkerOutputAnswer>.Refuse(WorkerProtocol.OutputRefused, "The output could not be put in place under its path.");
        }

        await WorkerTasksSql.PlacedAsync(db, hold.TaskId, path, length, ct);
        await transaction.CommitAsync(ct);
        return new WorkerAnswer<WorkerOutputAnswer>(new WorkerOutputAnswer(WorkerProtocol.Version, path, sha256, length));
    }

    /// <summary>
    /// Whether a file that could not be put in place could not because of where it goes, so that
    /// sending it again would end the same. Not when the disk is full, which passes, and not when the
    /// folders or the file are gone, which is the attempt's end.
    /// </summary>
    public static bool IsOfThePath(Exception e) =>
        e is UnauthorizedAccessException
        || (e is IOException io and not (DirectoryNotFoundException or FileNotFoundException) && !FullDisk.Is(io));

    // ---- how it ended ------------------------------------------------------------------------

    /// <summary>
    /// The step ended on the worker: its result is put where every step's lies, for the engine to
    /// judge as any, and the task waits to be read. Said again of a task already reported so, it
    /// changes nothing.
    /// </summary>
    public async Task<WorkerAnswer<WorkerAcknowledgement>> CompleteAsync(
        PipelineWorker worker, Guid taskId, string? lease, WorkerComplete complete, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(complete);
        var result = complete.Result is { ValueKind: JsonValueKind.Object } given ? ResultOf(given) : null;
        if (result is not null && Encoding.UTF8.GetByteCount(result) > StepContract.MaxResultBytes)
        {
            return WorkerAnswer<WorkerAcknowledgement>.Refuse(
                WorkerProtocol.OutputTooLarge, $"A step's result may be {StepContract.MaxResultBytes} bytes.");
        }

        var outcome = new WorkerOutcome(complete.ExitCode, complete.TimedOut, complete.WallSeconds, Measured(complete.Resources));
        return await ReportAsync(worker, taskId, lease, outcome, WorkerTaskClosings.Completed, async task =>
        {
            // Written beside the outputs first: the lock is held for a rename, not for a write.
            var folders = FoldersOf(task);
            var part = Path.Combine(StepFolders.PartsOf(folders), Guid.NewGuid().ToString("N"));
            if (result is not null)
            {
                await File.WriteAllTextAsync(part, result, ct);
            }

            return (part, () =>
            {
                var place = Path.Combine(folders.Output, StepContract.ResultFile);
                if (result is null)
                {
                    File.Delete(place);
                }
                else
                {
                    File.Move(part, place, overwrite: true);
                }
            });
        }, ct);
    }

    /// <summary>The worker gives the step up. Its own words go to the step's log and nowhere else.</summary>
    public Task<WorkerAnswer<WorkerAcknowledgement>> FailAsync(
        PipelineWorker worker, Guid taskId, string? lease, WorkerFail fail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fail);
        return ReportAsync(
            worker, taskId, lease, new WorkerOutcome(StepExitCodes.NotSeen, false, 0, GaveUp: fail.Reason, Code: fail.Code), WorkerTaskClosings.Failed,
            task => Task.FromResult<(string?, Action)>((null, () =>
            {
                if (!string.IsNullOrWhiteSpace(fail.Message))
                {
                    sinks.Write(task.AttemptId, StepLogStreams.Engine, fail.Message.TrimEnd() + "\n");
                }
            })), ct);
    }

    private async Task<WorkerAnswer<WorkerAcknowledgement>> ReportAsync(
        PipelineWorker worker, Guid taskId, string? lease, WorkerOutcome outcome, string closesAs,
        Func<PipelineWorkerTask, Task<(string? Part, Action Put)>> prepare, CancellationToken ct)
    {
        var said = new WorkerAnswer<WorkerAcknowledgement>(new WorkerAcknowledgement(WorkerProtocol.Version));
        var (task, hold, refused) = await FindAsync<WorkerAcknowledgement>(worker, taskId, lease, ct, reported: closesAs);
        if (refused is not null)
        {
            return refused;
        }

        if (task!.State != PipelineWorkerTaskState.Claimed)
        {
            return said;
        }

        string? part = null;
        try
        {
            (part, var put) = await prepare(task);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await WorkerTasksSql.HoldAsync(db, hold!, ct) is null)
            {
                // Lost meanwhile — or told already, by this report's first sending.
                (_, _, refused) = await FindAsync<WorkerAcknowledgement>(worker, taskId, lease, ct, reported: closesAs, claimed: false);
                return refused ?? said;
            }

            put();
            await WorkerTasksSql.ReportedAsync(db, taskId, WorkerProtocol.ToJson(outcome), ct);
            await transaction.CommitAsync(ct);
            return said;
        }
        catch (DirectoryNotFoundException)
        {
            return WorkerAnswer<WorkerAcknowledgement>.Refuse(WorkerProtocol.NotHeld);
        }
        finally
        {
            if (part is not null)
            {
                TryDelete(part);
            }
        }
    }

    /// <summary>A step's result as it is written down: as it was sent, but for a code that is not a compile's own.</summary>
    private static string ResultOf(JsonElement given)
    {
        if (!given.TryGetProperty("errorCode", out var code) || code.ValueKind != JsonValueKind.String || WorkerFailureCodes.IsACompiles(code.GetString()))
        {
            return given.GetRawText();
        }

        var result = JsonObject.Create(given)!;
        result["errorCode"] = PipelineFailureSentences.WorkerRefused;
        return result.ToJsonString();
    }

    /// <summary>What a worker's runner measured, when it is what the step contract says figures are; else nothing.</summary>
    private static JsonElement? Measured(JsonElement? resources) =>
        resources is { ValueKind: JsonValueKind.Object } given
        && Encoding.UTF8.GetByteCount(given.GetRawText()) <= StepContract.MaxResourcesBytes
        && PipelineSchemaValidation.Validate(PipelineSchemas.StepResourcesV1, given).Count == 0
            ? given
            : null;

    // ---- whose task it is --------------------------------------------------------------------

    /// <summary>
    /// The task a call is about, if it is this worker's under this lease, or how the call is refused:
    /// a task there is not and one of another worker are one answer. A first look only; whatever acts
    /// asks again as it acts.
    /// </summary>
    /// <param name="reported">For a report: the closing that says the same thing was told before.</param>
    /// <param name="claimed">Whether a task still claimed is an answer; false once it is known not to be held.</param>
    private Task<(PipelineWorkerTask? Task, WorkerHold? Hold, WorkerAnswer<T>? Refused)> FindAsync<T>(
        PipelineWorker worker, Guid taskId, string? lease, CancellationToken ct, string? reported = null, bool claimed = true)
        where T : class =>
        FindAsync<T>(worker, taskId, WorkerTokens.IsPlausibleLease(lease) ? WorkerTokens.Hash(lease!) : null, ct, reported, claimed);

    private async Task<(PipelineWorkerTask? Task, WorkerHold? Hold, WorkerAnswer<T>? Refused)> FindAsync<T>(
        PipelineWorker worker, Guid taskId, byte[]? lease, CancellationToken ct, string? reported = null, bool claimed = true)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(worker);
        var task = await db.PipelineWorkerTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId && t.WorkerId == worker.Id, ct);
        if (task is null)
        {
            return (null, null, WorkerAnswer<T>.Refuse(WorkerProtocol.TaskNotFound));
        }

        var isHolder = lease is not null && task.LeaseHash is { } current && CryptographicOperations.FixedTimeEquals(current, lease);
        var goes = task.State switch
        {
            PipelineWorkerTaskState.Claimed => claimed,
            PipelineWorkerTaskState.Reported => reported is not null,
            PipelineWorkerTaskState.Closed => reported is not null && task.ClosedAs == reported,
            _ => false,
        };
        return isHolder && goes
            ? (task, new WorkerHold(taskId, worker.Id, lease!), null)
            : (null, null, WorkerAnswer<T>.Refuse(WorkerProtocol.NotHeld));
    }

    private StepFolderPaths FoldersOf(PipelineWorkerTask task) =>
        StepFolders.For(pipeline.Value.WorkRoot(files.Value.Root), task.AttemptId);

    /// <summary>
    /// Gives the database connection back to the pool while a claim waits or a file is transferred:
    /// raw statements open it, and it would stay open as long as the call.
    /// </summary>
    private async Task LetGoAsync()
    {
        if (db.Database.CurrentTransaction is null)
        {
            await db.Database.GetDbConnection().CloseAsync();
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "A file a build worker sent could not be removed; it goes with its step's folder");
        }
    }
}
