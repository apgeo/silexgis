// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Storage;

namespace SilexGis.Domain.Entities;

/// <summary>
/// The last level of one linked repository's builds against its space limit that its people were
/// told about, or that it fell back to. One row per repository, written by the storage check, and
/// gone with the repository.
/// </summary>
/// <remarks>
/// <para>
/// It exists so a crossing is told once rather than on every pass, as <see cref="StorageAlertState"/>
/// does for the installation's own limits: a repository sitting at 92 % for a week is told once. A
/// fall back is recorded too, silently, so filling up again is a new crossing.
/// </para>
/// <para>
/// A row of its own rather than a column of the repository's: the level is the check's state, not
/// a setting of the link, and writing it every hour must not move the link's own change time or
/// reach whatever records changes to a link.
/// </para>
/// </remarks>
public class PipelineProjectStoreState
{
    /// <summary>The repository this is the state of; the row's key.</summary>
    public Guid PipelineProjectId { get; set; }

    /// <summary>The level last told, or last fallen back to.</summary>
    public StorageLevel Level { get; set; }

    /// <summary>When <see cref="Level"/> last changed.</summary>
    public DateTimeOffset ChangedAt { get; set; }
}
