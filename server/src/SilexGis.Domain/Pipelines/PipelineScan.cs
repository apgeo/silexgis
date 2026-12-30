// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>A scan a definition names, for each release's survey to be measured against.</summary>
/// <param name="Id">The name it is known by on the pages.</param>
/// <param name="Scan">
/// The survey of a cave the scan is kept as. Whether there is one, and whose, is not known here and
/// is never told by a build: whoever may push writes the file, and naming a scan gives nobody a
/// right to it.
/// </param>
/// <param name="Target">The target whose survey is measured.</param>
/// <param name="WarnOver">The distance over which nine of ten stations being further off is a warning, in metres; null for none.</param>
public sealed record PipelineScan(string Id, Guid Scan, string Target, double? WarnOver)
{
    /// <summary>The most scans one definition names.</summary>
    public const int MaxScans = 8;

    /// <summary>The smallest distance worth a warning: the cells scans are compared by are no finer.</summary>
    public const double LeastWarnOverM = 0.05;

    public const double MostWarnOverM = 50;
}
