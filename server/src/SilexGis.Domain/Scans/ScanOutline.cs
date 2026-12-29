// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Buffers.Binary;

namespace SilexGis.Domain.Scans;

/// <summary>
/// The rock a scan covers, small enough to be held whole: the mean point of every cell of the cloud
/// that holds points, as the outline step writes it. What a survey is compared with.
/// </summary>
/// <remarks>
/// <para>
/// In the cloud's own frame, not the tiles': the tiles' zero point moves when tiling is done again
/// from another copy of the cloud, and an outline made once must not move with it.
/// </para>
/// <para>
/// The file, little-endian: eight bytes <c>SXOUTL01</c>; the base, three doubles in metres; the
/// cell's size, a double in metres; the number of cells, an unsigned 32-bit number; and for each
/// cell its mean point as three signed 32-bit millimetres from the base.
/// </para>
/// <para>
/// It is written by a worker whose output is not trusted, so every value is checked before it is
/// used, the size of what is asked of memory first of all, and one bad value refuses the file: an
/// outline that is partly wrong would answer a comparison with wrong figures and no sign of it.
/// </para>
/// </remarks>
public sealed class ScanOutline
{
    /// <summary>The most cells an outline holds.</summary>
    public const int MaxCells = 4_000_000;

    /// <summary>What comes before the cells.</summary>
    public const int HeaderBytes = 44;

    /// <summary>The bytes of one cell.</summary>
    public const int CellBytes = 12;

    /// <summary>The largest an outline's file can be: 48 MB.</summary>
    public const long MaxBytes = HeaderBytes + ((long)MaxCells * CellBytes);

    /// <summary>The furthest a cell may stand from the base, along any axis: no cave is 50 km across.</summary>
    public const int MaxOffsetM = 50_000;

    /// <summary>The smallest and largest cell the step makes, in metres.</summary>
    public const double MinCellM = 0.05;

    /// <inheritdoc cref="MinCellM"/>
    public const double MaxCellM = 0.5;

    /// <summary>Further than any coordinate a map projection gives.</summary>
    private const double MaxBase = 1e8;

    private readonly int[] millimetres;

    /// <summary>An outline of cells already known to be good; a file is read by <see cref="ReadAsync"/>.</summary>
    /// <param name="origin">The point the cells are counted from.</param>
    /// <param name="cellM">The size of a cell.</param>
    /// <param name="millimetres">Three numbers a cell.</param>
    public ScanOutline((double X, double Y, double Z) origin, double cellM, int[] millimetres)
    {
        ArgumentNullException.ThrowIfNull(millimetres);
        Base = origin;
        CellM = cellM;
        this.millimetres = millimetres;
    }

    /// <summary>The point the cells' offsets are counted from, in the cloud's own frame.</summary>
    public (double X, double Y, double Z) Base { get; }

    /// <summary>The size of a cell, in metres.</summary>
    public double CellM { get; }

    /// <summary>How many cells hold points.</summary>
    public int Count => millimetres.Length / 3;

    /// <summary>Every cell's mean point, three numbers each, in millimetres from <see cref="Base"/>.</summary>
    public ReadOnlySpan<int> Millimetres => millimetres;

    /// <summary>Reads an outline, or says what is wrong with it.</summary>
    /// <param name="stream">The file, from its beginning.</param>
    /// <param name="length">How long it is. Nothing is set aside for cells before this and the number the file gives agree.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static async Task<(ScanOutline? Outline, string? Problem)> ReadAsync(Stream stream, long length, CancellationToken ct)
    {
        int[]? cells = null;
        var (header, problem) = await WalkAsync(stream, length, askedCellM: null, count => cells = new int[count * 3], (at, value) => cells![at] = value, ct);
        return header is null ? (null, problem) : (new ScanOutline(header.Value.Base, header.Value.CellM, cells!), null);
    }

    /// <summary>
    /// What is wrong with an outline a worker has just written, or null when nothing is. Holds no
    /// more of the file than a block at a time.
    /// </summary>
    /// <param name="stream">The file, from its beginning.</param>
    /// <param name="length">How long it is.</param>
    /// <param name="askedCellM">The cell asked for, which the worker may only have doubled.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static async Task<string?> ProblemOfAsync(Stream stream, long length, double askedCellM, CancellationToken ct) =>
        (await WalkAsync(stream, length, askedCellM, static _ => { }, static (_, _) => { }, ct)).Problem;

    private static async Task<(((double X, double Y, double Z) Base, double CellM)? Header, string? Problem)> WalkAsync(
        Stream stream, long length, double? askedCellM, Action<int> begin, Action<int, int> take, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (length < HeaderBytes || length > MaxBytes)
        {
            return (null, "it is not of a size an outline can have");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            if (await stream.ReadAtLeastAsync(buffer.AsMemory(0, HeaderBytes), HeaderBytes, throwOnEndOfStream: false, ct) < HeaderBytes)
            {
                return (null, "it is shorter than it was said to be");
            }

            var head = buffer.AsSpan(0, HeaderBytes);
            if (!head[..8].SequenceEqual("SXOUTL01"u8))
            {
                return (null, "it does not begin as an outline does");
            }

            var origin = (
                X: BinaryPrimitives.ReadDoubleLittleEndian(head[8..]),
                Y: BinaryPrimitives.ReadDoubleLittleEndian(head[16..]),
                Z: BinaryPrimitives.ReadDoubleLittleEndian(head[24..]));
            // Written so that a value that is no number fails too.
            if (!(Math.Abs(origin.X) <= MaxBase && Math.Abs(origin.Y) <= MaxBase && Math.Abs(origin.Z) <= MaxBase))
            {
                return (null, "its base is not a point");
            }

            var cellM = BinaryPrimitives.ReadDoubleLittleEndian(head[32..]);
            if (!(cellM >= MinCellM - 1e-9 && cellM <= MaxCellM + 1e-9) || (askedCellM is { } asked && !IsDoubled(asked, cellM)))
            {
                return (null, "its cells are not of a size that was asked for");
            }

            var count = BinaryPrimitives.ReadUInt32LittleEndian(head[40..]);
            if (count is 0 or > MaxCells || length != HeaderBytes + ((long)count * CellBytes))
            {
                return (null, "the number of cells it gives is not the number it holds");
            }

            begin((int)count);
            const int Furthest = MaxOffsetM * 1000;
            var total = (int)count * 3;
            for (var at = 0; at < total;)
            {
                var wanted = Math.Min(buffer.Length / 4, total - at) * 4;
                if (await stream.ReadAtLeastAsync(buffer.AsMemory(0, wanted), wanted, throwOnEndOfStream: false, ct) < wanted)
                {
                    return (null, "it is shorter than it was said to be");
                }

                for (var i = 0; i < wanted; i += 4)
                {
                    var value = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(i));
                    if (value is < -Furthest or > Furthest)
                    {
                        return (null, "it holds a point too far from the others to be of the same cave");
                    }

                    take(at++, value);
                }
            }

            return ((origin, cellM), null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsDoubled(double asked, double made)
    {
        for (var cell = asked; cell <= MaxCellM + 1e-9; cell *= 2)
        {
            if (Math.Abs(cell - made) < 1e-9)
            {
                return true;
            }
        }

        return false;
    }
}
