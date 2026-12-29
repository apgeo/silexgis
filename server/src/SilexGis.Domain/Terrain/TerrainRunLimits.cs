// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Terrain;

/// <summary>
/// How many runs over the ground one account may have at once, for each kind of run by itself:
/// water-flow runs, and searches for sinkholes and entrances.
/// </summary>
/// <remarks>
/// A run holds the one terrain worker for minutes and leaves pictures or thousands of outlines
/// behind, so without a limit a single account could keep everybody else waiting or fill the disk.
/// </remarks>
public static class TerrainRunLimits
{
    /// <summary>The most an account may have waiting or being computed.</summary>
    public const int MaxWaiting = 3;

    /// <summary>The most an account may keep, whatever became of them; past it one has to be deleted first.</summary>
    public const int MaxKept = 50;
}
