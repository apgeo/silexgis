// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Runtime.InteropServices;
using SilexGis.Domain.Terrain;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>What a catchment is walked over: each cell's direction and how many cells drain through it.</summary>
public sealed record TerrainFlowCells(byte[] Directions, float[] Upslope);

/// <summary>
/// Keeps a run's directions beside its pictures, as compressed plain numbers.
/// </summary>
/// <remarks>
/// Not a raster, on purpose. They are read while somebody waits for a catchment, in a request, and
/// the raster library is safe on one thread at a time; reading them back takes nothing but the
/// runtime. Nothing outside this application reads the file.
/// </remarks>
public static class TerrainFlowStore
{
    public const string FileName = "flow.bin";

    // The first bytes of the file: a file of any other layout is refused rather than misread.
    private const int Mark = 0x31574C46;

    public static async Task WriteAsync(string path, TerrainFlowCells cells, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Directions.Length != cells.Upslope.Length)
        {
            throw new ArgumentException("One drained count for every direction.", nameof(cells));
        }

        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await using var packed = new DeflateStream(file, CompressionLevel.Fastest);
        int[] head = [Mark, cells.Directions.Length];
        await packed.WriteAsync(MemoryMarshal.AsBytes(head.AsSpan()).ToArray(), ct);
        await packed.WriteAsync(cells.Directions, ct);
        await packed.WriteAsync(MemoryMarshal.AsBytes(cells.Upslope.AsSpan()).ToArray(), ct);
    }

    /// <summary>The cells of a run, or null when its file is gone or is not one of this size.</summary>
    public static async Task<TerrainFlowCells?> ReadAsync(string path, int cellCount, CancellationToken ct)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var packed = new DeflateStream(file, CompressionMode.Decompress);
            var head = new byte[2 * sizeof(int)];
            await packed.ReadExactlyAsync(head, ct);
            var numbers = MemoryMarshal.Cast<byte, int>(head);
            if (numbers[0] != Mark || numbers[1] != cellCount)
            {
                return null;
            }

            var directions = new byte[cellCount];
            await packed.ReadExactlyAsync(directions, ct);
            var raw = new byte[(long)cellCount * sizeof(float)];
            await packed.ReadExactlyAsync(raw, ct);
            return directions.All(d => TerrainFlowDirections.IsDirection(d))
                ? new TerrainFlowCells(directions, MemoryMarshal.Cast<byte, float>(raw).ToArray())
                : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
