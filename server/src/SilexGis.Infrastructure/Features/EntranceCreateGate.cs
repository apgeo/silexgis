// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Features;

/// <summary>Why a new entrance of a cave may not be written by the caller.</summary>
public enum EntranceCreateRefusal
{
    /// <summary>It may.</summary>
    None,

    /// <summary>There is no such cave, or the caller may not read it: one answer for both.</summary>
    CaveNotFound,

    /// <summary>The caller may read the cave and may not change it.</summary>
    CaveWriteRequired,

    /// <summary>The entrance would be the main one, and the caller may not be shown where the cave is.</summary>
    LocationForbidden,
}

/// <summary>What asking to add an entrance to a cave answered: the refusal, the cave, and whether it has none yet.</summary>
/// <param name="Refusal">Why not, or <see cref="EntranceCreateRefusal.None"/>.</param>
/// <param name="Cave">The cave, when the caller may read it.</param>
/// <param name="IsFirst">The cave has no entrance yet, so the new one becomes its main one.</param>
public sealed record EntranceCreateDecision(EntranceCreateRefusal Refusal, Feature? Cave, bool IsFirst)
{
    /// <summary>The entrance is written as the cave's main one.</summary>
    public bool BecomesMain(bool askedMain) => askedMain || IsFirst;
}

/// <summary>
/// The one rule of who may add an entrance to a cave, asked by every path that adds one a person
/// asked for: the entrances' own route and a survey's flagged station made an entrance.
/// </summary>
/// <remarks>
/// <para>
/// Read on the cave, else the cave is not found; Write on the cave, else refused. Then the main
/// entrance: it is the cave's own position, so writing one is a write to the cave's location and
/// not an addition beside it, and a caller who may not be shown that location may not overwrite
/// it either — otherwise a protected cave can be moved anywhere by somebody who was never allowed
/// to know where it was. A cave's first entrance is its main one whatever the request says.
/// </para>
/// <para>
/// A further entrance stays open to a caller without the exact location: its coordinates are the
/// caller's own, and answering them back discloses nothing. That holds exactly while the row
/// written is a new one beside the cave's point, never the point itself.
/// </para>
/// </remarks>
public static class EntranceCreateGate
{
    /// <summary>Whether <paramref name="ctx"/> may add an entrance to <paramref name="caveId"/>, the main one if <paramref name="askedMain"/>.</summary>
    public static async Task<EntranceCreateDecision> DecideAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext? ctx,
        Guid caveId,
        bool askedMain,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(protection);
        var cave = await db.Features.FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
        if (cave is null || !(await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed)
        {
            return new EntranceCreateDecision(EntranceCreateRefusal.CaveNotFound, null, false);
        }

        if (!(await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed)
        {
            return new EntranceCreateDecision(EntranceCreateRefusal.CaveWriteRequired, cave, false);
        }

        var isFirst = !await db.CaveEntrances.AnyAsync(e => e.CaveFeatureId == caveId, ct);
        if ((askedMain || isFirst) && !(await protection.ExactViewIdsAsync(ctx, [caveId], ct)).Contains(caveId))
        {
            return new EntranceCreateDecision(EntranceCreateRefusal.LocationForbidden, cave, isFirst);
        }

        return new EntranceCreateDecision(EntranceCreateRefusal.None, cave, isFirst);
    }
}
