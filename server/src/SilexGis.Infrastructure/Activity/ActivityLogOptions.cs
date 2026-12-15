// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// How this deployment runs the activity log's writer. The same configuration section holds the
/// defaults of what the log keeps (read through the settings an administrator changes); the two
/// share no member name, so neither reads the other's keys.
/// </summary>
public sealed class ActivityLogOptions
{
    public const string SectionName = "ActivityLog";

    /// <summary>
    /// How often each node reads the switches an administrator saved, so a change made on one
    /// node reaches the others. The node that saved a change follows it at once whatever this
    /// says. Zero or negative reads them only at start-up, which suits an installation of one
    /// node.
    /// </summary>
    public int RefreshSeconds { get; set; } = 30;
}
