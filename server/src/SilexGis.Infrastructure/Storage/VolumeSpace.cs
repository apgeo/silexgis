// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Storage;

/// <summary>What a volume holds: the bytes that can still be written to it, and its size.</summary>
public readonly record struct VolumeFigures(long FreeBytes, long TotalBytes)
{
    /// <summary>
    /// Whether two directories may be on one disk, going by what their volumes say of themselves.
    /// </summary>
    /// <remarks>
    /// The mount points do not tell: two container volumes are two mounts and usually one disk under
    /// both. One disk gives the same size through each. Where a pool is divided into file systems of
    /// no fixed size the sizes differ and the free space agrees, but for what is written between the
    /// two readings. Two disks taken for one by chance make a scan wait that could have been refused
    /// at once; one disk taken for two would refuse a scan that only had to wait.
    /// </remarks>
    public bool MayBeOneWith(VolumeFigures other) =>
        TotalBytes == other.TotalBytes || Math.Abs(FreeBytes - other.FreeBytes) <= Math.Max(FreeBytes, other.FreeBytes) / 100;
}

/// <summary>Reads how much room is left on the volume a directory is on.</summary>
public class VolumeSpace
{
    /// <summary>
    /// The volume holding <paramref name="directory"/>, or null when it cannot be read. The directory
    /// is made first so that a fresh installation, whose store has never been written, still answers
    /// for the volume it will be on.
    /// </summary>
    public virtual VolumeFigures? Read(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var drive = new DriveInfo(directory);
            return new VolumeFigures(drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
