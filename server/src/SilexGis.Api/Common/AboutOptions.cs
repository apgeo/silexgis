// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Api.Common;

/// <summary>
/// Public "About" information. <see cref="SourceUrl"/> must point at the source code of the
/// running (possibly modified) instance — this is the AGPL §13 compliance knob:
/// operators of modified instances set SILEXGIS__About__SourceUrl to their fork.
/// </summary>
public sealed class AboutOptions
{
    public const string SectionName = "About";

    public string SourceUrl { get; set; } = "https://github.com/apgeo/silexgis";

    /// <summary>
    /// What this installation calls itself: in the messages it sends (the <c>{appName}</c>
    /// placeholder every message template may use) and in the header of pages seen without an
    /// account.
    /// </summary>
    public string InstanceName { get; set; } = "SilexGIS";
}
