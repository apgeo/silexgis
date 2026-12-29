// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Features;

/// <summary>What a caller may do with one entrance.</summary>
/// <param name="Allowed">Whether the action asked about is theirs.</param>
/// <param name="ByOwnRule">
/// Whether a rule written on the entrance itself decided. When false nobody wrote one, and the
/// answer is the one the asking route gave before such rules counted.
/// </param>
/// <param name="ReachesCave">
/// Whether the caller may also do what changes the cave along with the entrance: choose which
/// entrance is the main one, move the main one, or delete it. The cave stands on the map where its
/// main entrance does, so these are edits of the cave, and a rule on one entrance does not give them.
/// </param>
public readonly record struct EntranceRight(bool Allowed, bool ByOwnRule, bool ReachesCave)
{
    /// <summary>
    /// Whether a rule on the entrance gave the action to somebody who may not change the cave: they
    /// hold the entrance and not what the cave takes from it.
    /// </summary>
    public bool EntranceOnly => Allowed && ByOwnRule && !ReachesCave;
}

/// <summary>
/// The one rule of who may read, edit and delete an existing entrance, asked by every path that does
/// one of them: the entrances' own routes, the uniform feature address, the phone upload and its
/// undo, the restore of a field from the history and of a deleted entrance, the position taken from
/// a photograph, the altitude filled from the elevation model.
/// </summary>
/// <remarks>
/// <para>
/// <b>A rule written on the entrance decides,</b> whichever way it says and whatever the cave's rules
/// say: the part outranks the whole. "On the entrance" means a rule whose scope is exactly that row —
/// a rule on an area, a set or a whole kind is not one, and neither is owning the entrance, which it
/// has from its cave. A refusal to read it refuses everything else too.
/// </para>
/// <para>
/// <b>Without one, the cave decides,</b> as for every other part of the cave: Read for reading, Write
/// for editing and for deleting. Paths that ask something else of an entrance without a rule hand
/// that question in, and it is asked exactly there — so a person nobody wrote a rule for has the
/// same rights on every path as before.
/// </para>
/// <para>
/// <b>Deleting</b> is given by a rule that allows Delete. A rule that refuses editing refuses
/// deleting with it; one that allows only editing says nothing about deleting, and the cave decides.
/// </para>
/// <para>Adding an entrance is not asked here: there is no entrance yet to have a rule (<see cref="EntranceCreateGate"/>).</para>
/// </remarks>
public static class EntranceRights
{
    /// <summary>The refusal of a change that would move the cave, to somebody who holds only the entrance.</summary>
    public const string CaveWriteRequiredCode = "entrance.cave_write_required";

    /// <summary>Whether <paramref name="ctx"/> may do <paramref name="action"/> (Read, Write or Delete) on the entrance.</summary>
    /// <param name="access">Decides each single question.</param>
    /// <param name="ctx">The caller; anonymous is refused.</param>
    /// <param name="action">Read, Write or Delete.</param>
    /// <param name="entrance">The entrance's feature row.</param>
    /// <param name="cave">The feature row of the cave it belongs to.</param>
    /// <param name="withoutRule">What this path asks when no rule is written on the entrance; the cave's answer when left out.</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<EntranceRight> DecideAsync(
        IAccessService access,
        AccessContext? ctx,
        AccessAction action,
        Feature entrance,
        Feature cave,
        Func<Task<bool>>? withoutRule = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(entrance);
        ArgumentNullException.ThrowIfNull(cave);

        if (await OwnRuleAsync(access, ctx, action, entrance, ct) is { } ruled)
        {
            return new EntranceRight(ruled, ByOwnRule: true, ruled && await MayChangeCaveAsync(access, ctx, cave, ct));
        }

        var allowed = withoutRule is not null
            ? await withoutRule()
            : (await access.DecideAsync(ctx, action == AccessAction.Read ? AccessAction.Read : AccessAction.Write, cave, ct)).Allowed;
        return new EntranceRight(allowed, ByOwnRule: false, allowed && await MayChangeCaveAsync(access, ctx, cave, ct));
    }

    /// <summary>
    /// Of these entrances, the ones a rule written on the entrance itself keeps from the caller: what
    /// a listing that goes by the cave has to leave out.
    /// </summary>
    public static async Task<HashSet<Guid>> RefusedIdsAsync(
        SilexGisDbContext db,
        IAccessService access,
        AccessContext? ctx,
        IReadOnlyCollection<Guid> entranceIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(access);
        if (ctx is null || ctx.IsFullAdmin || entranceIds.Count == 0)
        {
            return [];
        }

        // A caller holds few rules that name a single row, or none: a cave with a thousand entrances
        // costs no query here.
        var named = NamedByRule(ctx, entranceIds);
        if (named.Count == 0)
        {
            return [];
        }

        var refused = new HashSet<Guid>();
        foreach (var row in await db.Features.AsNoTracking().Where(f => named.Contains(f.Id)).ToListAsync(ct))
        {
            if (await OwnRuleAsync(access, ctx, AccessAction.Read, row, ct) == false)
            {
                refused.Add(row.Id);
            }
        }

        return refused;
    }

    /// <summary>
    /// For each entrance of one readable cave, whether the caller may edit it and whether they may
    /// delete it: what a listing says so that a page offers only what will be accepted.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, (bool Edit, bool Delete)>> InCaveAsync(
        IAccessService access,
        AccessContext? ctx,
        Feature cave,
        IReadOnlyCollection<CaveEntrance> entrances,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(entrances);
        var writesCave = (await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed;
        var named = NamedByRule(ctx, [.. entrances.Select(e => e.Id)]);
        var rights = new Dictionary<Guid, (bool Edit, bool Delete)>(entrances.Count);
        foreach (var entrance in entrances)
        {
            if (!named.Contains(entrance.Id))
            {
                rights[entrance.Id] = (writesCave, writesCave);
                continue;
            }

            var edit = await DecideAsync(access, ctx, AccessAction.Write, entrance.Feature, cave, ct: ct);
            var delete = await DecideAsync(access, ctx, AccessAction.Delete, entrance.Feature, cave, ct: ct);
            rights[entrance.Id] = (edit.Allowed, delete.Allowed && !(entrance.IsMain && delete.EntranceOnly));
        }

        return rights;
    }

    /// <summary>The ones of these entrances that a rule reaching the caller names. No other can have a rule of its own.</summary>
    public static HashSet<Guid> NamedByRule(AccessContext? ctx, IReadOnlyCollection<Guid> entranceIds)
    {
        if (ctx is null)
        {
            return [];
        }

        var named = ctx.Entries
            .Where(e => e.Domain == AccessDomain.Features
                && e.ScopeKind == AccessScopeKind.Object
                && e.ScopeFeatureId is not null)
            .Select(e => e.ScopeFeatureId!.Value)
            .ToHashSet();
        named.IntersectWith(entranceIds);
        return named;
    }

    /// <summary>What a rule written on the entrance says about the action; null when none speaks about it.</summary>
    private static async Task<bool?> OwnRuleAsync(
        IAccessService access, AccessContext? ctx, AccessAction action, Feature entrance, CancellationToken ct)
    {
        var own = await access.DecideAsync(ctx, action, entrance, ct);
        if (own.Level == AccessLevel.Object)
        {
            return own.Allowed;
        }

        return action == AccessAction.Delete
            && await access.DecideAsync(ctx, AccessAction.Write, entrance, ct) is { Allowed: false, Level: AccessLevel.Object }
                ? false
                : null;
    }

    private static async Task<bool> MayChangeCaveAsync(
        IAccessService access, AccessContext? ctx, Feature cave, CancellationToken ct) =>
        (await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed
        && (await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed;
}
