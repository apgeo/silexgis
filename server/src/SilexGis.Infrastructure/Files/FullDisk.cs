// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Files;

/// <summary>Whether a failed write failed because the device, or the account's share of it, is full.</summary>
/// <remarks>
/// The runtime raises a plain <see cref="IOException"/> for these and tells them apart only by the
/// number it carries: on Linux and macOS the error number itself (no space left on the device; over
/// the disk quota — 122 on Linux), on Windows the system error wrapped as a result code (disk full;
/// handle disk full).
/// </remarks>
public static class FullDisk
{
    public static bool Is(IOException e)
    {
        ArgumentNullException.ThrowIfNull(e);
        const int NoSpaceLeft = 28;
        const int QuotaExceededLinux = 122;
        const int DiskFullWindows = unchecked((int)0x80070070);
        const int HandleDiskFullWindows = unchecked((int)0x80070027);
        return e.HResult is NoSpaceLeft or DiskFullWindows or HandleDiskFullWindows
            || (e.HResult == QuotaExceededLinux && OperatingSystem.IsLinux());
    }
}
