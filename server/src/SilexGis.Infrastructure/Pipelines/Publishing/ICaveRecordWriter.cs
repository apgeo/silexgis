// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes the figures of a cave's record a publication changes, through the tracked entity, so the
/// cave's history has the values before and after under the publisher's name.
/// </summary>
public interface ICaveRecordWriter
{
    /// <summary>
    /// Writes each change that is not withheld; answers every change as it was applied, a value
    /// outside what the record takes withheld with its code.
    /// </summary>
    Task<IReadOnlyList<CaveRecordChange>> WriteAsync(
        Guid caveFeatureId,
        IReadOnlyList<CaveRecordChange> changes,
        AccessContext publisher,
        CancellationToken ct);
}
