// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// One attempt's log, on its way to the database: what the step and the engine write is cleaned,
/// buffered, and appended in chunks every second or every 16 KiB.
/// </summary>
/// <remarks>
/// <para>
/// Text is cleaned before it is counted: <c>\r\n</c> becomes <c>\n</c>, and NUL, every other
/// control character but newline and tab, and a lone surrogate become U+FFFD — a log is read in a
/// browser, and its offsets are bytes of UTF-8. A chunk ends at a character boundary, never inside
/// one.
/// </para>
/// <para>
/// Every append is fenced on the attempt, of the step and of its job (<see cref="PipelineLogsSql"/>):
/// once either has left this attempt nothing more of it is written, and the writer drops the rest. When the log reaches
/// its cap one line says so, the log is marked truncated, and the rest of the attempt's output is
/// dropped and counted.
/// </para>
/// </remarks>
public sealed class StepLogWriter : IStepLogSink, IAsyncDisposable
{
    /// <summary>The most one chunk holds.</summary>
    public const int ChunkBytes = 16 * 1024;

    /// <summary>The line written where the log was cut.</summary>
    public const string CutLine = "[the log reached its limit and was cut here]\n";

    /// <summary>The line written where a write came faster than the log could be kept and its rest was left out.</summary>
    public const string OverflowLine = "\n[more output came at once than could wait to be written; the rest of it was left out here]\n";

    private const int MaxPendingBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory scopes;
    private readonly Guid stepRunId;
    private readonly long jobId;
    private readonly int attempt;
    private readonly long cap;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly List<(short Stream, StringBuilder Text)> pending = [];
    private readonly bool[] heldReturn = new bool[2];
    private readonly SemaphoreSlim flushing = new(1, 1);
    private readonly SemaphoreSlim due = new(0, 1);
    private readonly CancellationTokenSource stopping = new();
    private int pendingBytes;
    private int disposed;
    private bool stopped;
    private bool truncated;
    private bool fenced;
    private long dropped;
    private Task? loop;

    public StepLogWriter(IServiceScopeFactory scopes, Guid stepRunId, long jobId, int attempt, long cap, ILogger logger)
    {
        this.scopes = scopes;
        this.stepRunId = stepRunId;
        this.jobId = jobId;
        this.attempt = attempt;
        this.cap = cap;
        this.logger = logger;
    }

    /// <summary>Bytes of this attempt's output that were not written: past the cap, or after the step left the attempt.</summary>
    public long DroppedBytes => Interlocked.Read(ref dropped);

    /// <summary>Starts the flush every second, on connections of its own.</summary>
    public void Start() => loop ??= Task.Run(LoopAsync);

    public void Write(int stream, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var which = (short)(stream == StepLogStreams.Tool ? StepLogStreams.Tool : StepLogStreams.Engine);
        bool signal;
        lock (gate)
        {
            if (stopped || truncated || fenced)
            {
                Interlocked.Add(ref dropped, Encoding.UTF8.GetByteCount(text));
                return;
            }

            var clean = Clean(text, ref heldReturn[which]);
            if (clean.Length == 0)
            {
                return;
            }

            var bytes = Encoding.UTF8.GetByteCount(clean);
            if (pendingBytes + bytes > MaxPendingBytes)
            {
                // Cut rather than dropped whole: a failed compile's log arrives as one write, and
                // its head is where the compiler says what went wrong first.
                var room = MaxPendingBytes - pendingBytes - Encoding.UTF8.GetByteCount(OverflowLine);
                if (room <= 0)
                {
                    Interlocked.Add(ref dropped, bytes);
                    return;
                }

                var head = Chunks(clean, room).First();
                Interlocked.Add(ref dropped, bytes - Encoding.UTF8.GetByteCount(head));
                clean = head + OverflowLine;
                bytes = Encoding.UTF8.GetByteCount(clean);
            }

            if (pending.Count > 0 && pending[^1].Stream == which)
            {
                pending[^1].Text.Append(clean);
            }
            else
            {
                pending.Add((which, new StringBuilder(clean)));
            }

            var before = pendingBytes;
            pendingBytes += bytes;
            signal = before < ChunkBytes && pendingBytes >= ChunkBytes;
        }

        if (signal && due.CurrentCount == 0)
        {
            try
            {
                due.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    /// <summary>
    /// Writes what is buffered. On <paramref name="db"/> when given — inside the caller's transaction,
    /// so the lines commit or roll back with it — else on a connection of its own.
    /// </summary>
    public async Task FlushAsync(SilexGisDbContext? db, CancellationToken ct)
    {
        await flushing.WaitAsync(ct);
        try
        {
            List<(short Stream, string Text)> taken;
            lock (gate)
            {
                // A carriage return held back for a newline that never came is a control character.
                for (short s = 0; s < heldReturn.Length; s++)
                {
                    if (heldReturn[s] && stopped)
                    {
                        heldReturn[s] = false;
                        Append(s, "�");
                    }
                }

                taken = [.. pending.Select(p => (p.Stream, p.Text.ToString()))];
                pending.Clear();
                pendingBytes = 0;
            }

            if (taken.Count == 0)
            {
                return;
            }

            var written = new Written();
            try
            {
                if (db is not null)
                {
                    await WriteAsync(db, taken, written, ct);
                    return;
                }

                await using var scope = scopes.CreateAsyncScope();
                await WriteAsync(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), taken, written, ct);
            }
            catch (OperationCanceledException)
            {
                // Stopped midway — the step ended while a large write was going out: what was not
                // written goes back in front of the buffer for the close's own flush, instead of
                // being lost with the head of the log in it.
                PutBack(taken, written);
                throw;
            }
        }
        finally
        {
            flushing.Release();
        }
    }

    /// <summary>Stops the flush every second and takes no more text; what is buffered waits for <see cref="FlushAsync"/>.</summary>
    public async Task StopAsync()
    {
        lock (gate)
        {
            if (stopped)
            {
                return;
            }

            stopped = true;
        }

        await stopping.CancelAsync();
        if (loop is not null)
        {
            await loop;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        await StopAsync();
        if (DroppedBytes > 0)
        {
            logger.LogInformation(
                "Pipeline step {StepRunId}, attempt {Attempt}: {Bytes} bytes of log were not kept", stepRunId, attempt, DroppedBytes);
        }

        stopping.Dispose();
        flushing.Dispose();
        due.Dispose();
    }

    private async Task LoopAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await due.WaitAsync(FlushEvery, stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await FlushAsync(null, stopping.Token);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // The database is not answering: the lines are lost rather than held without end;
                // the close's own flush is what decides whether the attempt's record is written.
                logger.LogWarning(e, "Pipeline step {StepRunId}: a chunk of its log could not be written", stepRunId);
            }
        }
    }

    private async Task WriteAsync(SilexGisDbContext db, List<(short Stream, string Text)> taken, Written written, CancellationToken ct)
    {
        foreach (var (stream, text) in taken)
        {
            foreach (var chunk in Chunks(text))
            {
                if (truncated || fenced)
                {
                    Interlocked.Add(ref dropped, Encoding.UTF8.GetByteCount(chunk));
                    written.Offset += chunk.Length;
                    continue;
                }

                var length = Encoding.UTF8.GetByteCount(chunk);
                var outcome = await PipelineLogsSql.AppendAsync(db, stepRunId, jobId, attempt, stream, chunk, length, cap, ct);
                written.Offset += chunk.Length;
                switch (outcome)
                {
                    case LogAppend.Appended:
                        break;
                    case LogAppend.Fenced:
                        fenced = true;
                        Interlocked.Add(ref dropped, length);
                        break;
                    case LogAppend.CapReached:
                        truncated = true;
                        Interlocked.Add(ref dropped, length);
                        await PipelineLogsSql.AppendCutAsync(
                            db, stepRunId, jobId, attempt, (short)StepLogStreams.Engine, CutLine, Encoding.UTF8.GetByteCount(CutLine), cap, ct);
                        break;
                }
            }

            written.Item++;
            written.Offset = 0;
        }
    }

    /// <summary>Puts what a stopped flush had not written back in front of the buffer, in order.</summary>
    private void PutBack(List<(short Stream, string Text)> taken, Written written)
    {
        lock (gate)
        {
            for (var i = taken.Count - 1; i >= written.Item; i--)
            {
                var (stream, text) = taken[i];
                var rest = i == written.Item ? text[written.Offset..] : text;
                if (rest.Length == 0)
                {
                    continue;
                }

                if (pending.Count > 0 && pending[0].Stream == stream)
                {
                    pending[0].Text.Insert(0, rest);
                }
                else
                {
                    pending.Insert(0, (stream, new StringBuilder(rest)));
                }

                pendingBytes += Encoding.UTF8.GetByteCount(rest);
            }
        }
    }

    /// <summary>How far a flush got: the piece of the taken text it is in, and how many of its characters went out.</summary>
    private sealed class Written
    {
        public int Item { get; set; }

        public int Offset { get; set; }
    }

    private void Append(short stream, string text)
    {
        if (pending.Count > 0 && pending[^1].Stream == stream)
        {
            pending[^1].Text.Append(text);
        }
        else
        {
            pending.Add((stream, new StringBuilder(text)));
        }

        pendingBytes += Encoding.UTF8.GetByteCount(text);
    }

    /// <summary>Pieces of at most <see cref="ChunkBytes"/> bytes of UTF-8, each ending at a character boundary.</summary>
    internal static IEnumerable<string> Chunks(string text) => Chunks(text, ChunkBytes);

    /// <summary>Pieces of at most <paramref name="limit"/> bytes of UTF-8, each ending at a character boundary.</summary>
    private static IEnumerable<string> Chunks(string text, int limit)
    {
        var start = 0;
        var bytes = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            var width = pair ? 4 : text[i] < 0x80 ? 1 : text[i] < 0x800 ? 2 : 3;
            if (bytes + width > limit)
            {
                yield return text[start..i];
                start = i;
                bytes = 0;
            }

            bytes += width;
            if (pair)
            {
                i++;
            }
        }

        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    /// <summary>
    /// The text as it is kept. <paramref name="heldReturn"/> carries a carriage return that ended the
    /// previous write of the stream, so a <c>\r\n</c> split across two writes is still one newline.
    /// </summary>
    internal static string Clean(string text, ref bool heldReturn)
    {
        var clean = new StringBuilder(text.Length + 1);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (heldReturn)
            {
                heldReturn = false;
                if (c != '\n')
                {
                    clean.Append('�');
                }
            }

            if (c == '\r')
            {
                if (i + 1 < text.Length)
                {
                    if (text[i + 1] != '\n')
                    {
                        clean.Append('�');
                    }
                }
                else
                {
                    heldReturn = true;
                }

                continue;
            }

            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                clean.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            clean.Append(c is '\n' or '\t' ? c
                : char.IsControl(c) || char.IsSurrogate(c) ? '�'
                : c);
        }

        return clean.ToString();
    }
}
