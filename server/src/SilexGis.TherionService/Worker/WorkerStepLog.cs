// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.TherionService.Worker;

/// <summary>
/// A step's log on its way to the server: what the step's runner writes, each part with the side that
/// wrote it, kept until a sign of life has carried it. Bounded: when the server has not been reached
/// for long the oldest text is dropped, and a line says how much.
/// </summary>
/// <remarks>
/// A piece handed out is held until it is acknowledged, and handed out again unchanged until then, so
/// a piece whose answer was lost is sent under the offset it had and the server can tell it from a new
/// one.
/// </remarks>
public sealed class WorkerStepLog(int maxBytes = WorkerStepLog.DefaultMaxBytes) : IStepLogSink
{
    public const int DefaultMaxBytes = 1024 * 1024;

    // A sign of life is bounded as the JSON it is, and JSON writes a character outside plain ASCII in
    // six: a piece is held to what its text takes written so, not only to its bytes of UTF-8.
    private const int MaxPieceJsonBytes = 96 * 1024;

    private const int PartJsonBytes = 64;

    private const int MaxParts = 400;

    private readonly Lock gate = new();
    private readonly LinkedList<(int Stream, string Text, int Bytes)> parts = [];
    private long held;
    private long dropped;
    private long offset;
    private WorkerLogPiece? pending;

    /// <summary>Whether everything written has been carried and acknowledged.</summary>
    public bool IsEmpty
    {
        get
        {
            lock (gate)
            {
                return pending is null && parts.Count == 0 && dropped == 0;
            }
        }
    }

    public void Write(int stream, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Half of a character pair cannot be written as UTF-8: replaced here, so that both sides count
        // the same bytes.
        text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        lock (gate)
        {
            var bytes = Encoding.UTF8.GetByteCount(text);
            parts.AddLast((stream, text, bytes));
            held += bytes;
            while (held > maxBytes && parts.First is { } oldest)
            {
                var over = (int)Math.Min(held - maxBytes, int.MaxValue);
                parts.RemoveFirst();
                held -= oldest.Value.Bytes;
                if (over >= oldest.Value.Text.Length)
                {
                    dropped += oldest.Value.Bytes;
                    continue;
                }

                // A character is a byte or more, so as many characters as there are bytes too many are enough.
                var kept = oldest.Value.Text[Whole(oldest.Value.Text, over)..];
                var keptBytes = Encoding.UTF8.GetByteCount(kept);
                dropped += oldest.Value.Bytes - keptBytes;
                if (kept.Length > 0)
                {
                    parts.AddFirst((oldest.Value.Stream, kept, keptBytes));
                    held += keptBytes;
                }
            }
        }
    }

    /// <summary>The next piece to send — the one handed out before, until it is acknowledged; null when there is nothing.</summary>
    public WorkerLogPiece? Next()
    {
        lock (gate)
        {
            if (pending is not null)
            {
                return pending;
            }

            var taken = new List<WorkerLogPart>();
            var bytes = 0;
            var json = 0;
            if (dropped > 0)
            {
                var said = string.Create(
                    CultureInfo.InvariantCulture, $"[{dropped} bytes of this step's log were left out: the server could not be reached in time.]\n");
                taken.Add(new WorkerLogPart(WorkerProtocol.StreamEngine, said));
                bytes += said.Length;
                json += said.Length + PartJsonBytes;
                dropped = 0;
            }

            while (parts.First is { } first && taken.Count < MaxParts)
            {
                var (stream, text, size) = first.Value;
                var fits = Fitting(text, WorkerProtocol.MaxLogPieceBytes - bytes, MaxPieceJsonBytes - json - PartJsonBytes, out var usedBytes, out var usedJson);
                if (fits == 0)
                {
                    break;
                }

                parts.RemoveFirst();
                held -= size;
                Add(taken, stream == StepLogStreams.Tool ? WorkerProtocol.StreamTool : WorkerProtocol.StreamEngine, text[..fits]);
                bytes += usedBytes;
                json += usedJson + PartJsonBytes;
                if (fits < text.Length)
                {
                    parts.AddFirst((stream, text[fits..], size - usedBytes));
                    held += size - usedBytes;
                    break;
                }
            }

            pending = taken.Count == 0 ? null : new WorkerLogPiece(offset, taken);
            return pending;
        }
    }

    /// <summary>Says that <paramref name="piece"/>, the one last handed out, arrived — or will never be taken.</summary>
    public void Acknowledge(WorkerLogPiece piece)
    {
        ArgumentNullException.ThrowIfNull(piece);
        lock (gate)
        {
            if (ReferenceEquals(piece, pending))
            {
                offset += piece.ByteCount;
                pending = null;
            }
        }
    }

    // Consecutive text of one side is one part.
    private static void Add(List<WorkerLogPart> taken, string stream, string text)
    {
        if (taken.Count > 0 && taken[^1].Stream == stream)
        {
            taken[^1] = new WorkerLogPart(stream, taken[^1].Text + text);
        }
        else
        {
            taken.Add(new WorkerLogPart(stream, text));
        }
    }

    /// <summary>How many characters of the text's start fit both bounds, never half a pair.</summary>
    private static int Fitting(string text, int maxBytes, int maxJson, out int bytes, out int json)
    {
        bytes = 0;
        json = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var units = char.IsHighSurrogate(c) && i + 1 < text.Length ? 2 : 1;
            var utf8 = units == 2 ? 4 : c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
            var written = char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or ',' or ':' or ';' or '-' or '_' or '/' or '(' or ')' or '[' or ']' or '=' ? 1 : 6 * units;
            if (bytes + utf8 > maxBytes || json + written > maxJson)
            {
                break;
            }

            bytes += utf8;
            json += written;
            i += units;
        }

        return i;
    }

    // An index that does not fall inside a character pair.
    private static int Whole(string text, int index) =>
        index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) ? index + 1 : index;
}
