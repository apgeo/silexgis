// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// A person watching a cave: they are told when its map is updated. A person's own preference — it
/// gives nothing by itself, is never listed to anybody else, and goes with the account and with the
/// cave.
/// </summary>
public class CaveWatch
{
    public Guid UserId { get; set; }

    public Guid CaveFeatureId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
