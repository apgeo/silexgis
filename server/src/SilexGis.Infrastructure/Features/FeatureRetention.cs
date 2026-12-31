// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Features;

/// <summary>
/// When a deleted cave, entrance or surface feature goes for good, and which never do. The list of
/// what can be put back, the restore and the pass that removes all ask here, so that a date the
/// list shows is the one the other two go by.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is kept whatever the window.</b> A feature's row does more than describe a place: other
/// rules read it, deleted or not, to decide what may be shown of things that outlive it. A
/// photograph on a trip has its position withheld because the trip names a protected cave; a
/// position recorded without saying what it is of is exact only for somebody who may place every
/// protected feature there is; a document is refused to a person because a rule refuses them the
/// cave it is about. None of that can be asked of a row that is gone, and what it withheld would be
/// shown from the moment the row went. So these stay, deleted and restorable:
/// </para>
/// <list type="bullet">
/// <item>anything whose location is protected, by itself or by what contains it;</item>
/// <item>anything inside a cave that a rule denies to somebody;</item>
/// <item>anything joined to a protected feature by a link that places one end by the other: the
/// link goes with either end, and a photograph of the open one is withheld through it.</item>
/// </list>
/// <para>
/// <b>And what others still need.</b> A map sheet or a recording a phone sent, and a linked survey
/// repository, belong to a cave and are ended by their own means; an upload being processed is
/// writing to one. They keep their cave until they are gone.
/// </para>
/// </remarks>
public sealed class FeatureRetention(
    SilexGisDbContext db, IOptions<FeatureRetentionOptions> options, TimeProvider clock)
{
    /// <summary>
    /// For the top of each given deletion, when it goes for good, or null when nothing removes it.
    /// </summary>
    public Task<Dictionary<Guid, DateTimeOffset?>> RemovedAtAsync(
        IReadOnlyCollection<Guid> tops, CancellationToken ct = default) =>
        RemovedAtAsync(db, tops, options.Value.Window, ct);

    /// <summary>Whether a deleted feature's time to be put back is over.</summary>
    public async Task<bool> HasPassedAsync(Guid featureId, CancellationToken ct = default) =>
        IsPast((await RemovedAtAsync([featureId], ct))[featureId]);

    /// <summary>Whether the moment a deletion goes for good has come.</summary>
    public bool IsPast(DateTimeOffset? removedAt) => removedAt is { } at && at <= clock.GetUtcNow();

    /// <inheritdoc cref="RemovedAtAsync(IReadOnlyCollection{Guid}, CancellationToken)"/>
    public static async Task<Dictionary<Guid, DateTimeOffset?>> RemovedAtAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> tops, TimeSpan? window, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var dates = tops.Distinct().ToDictionary(id => id, _ => (DateTimeOffset?)null);
        if (window is null || dates.Count == 0)
        {
            return dates;
        }

        // Everything the removal of each would take, in whatever state it is.
        var ids = dates.Keys.ToArray();
        var taken = await (
                from a in db.FeatureAncestors
                join f in db.Features on a.FeatureId equals f.Id
                where ids.Contains(a.AncestorId)
                select new { Top = a.AncestorId, f.Id, f.DeletedAt })
            .IgnoreQueryFilters().AsNoTracking()
            .ToListAsync(ct);
        var held = await HeldAsync(db, [.. taken.Select(t => t.Id).Distinct()], ct);
        foreach (var deletion in taken.GroupBy(t => t.Top))
        {
            dates[deletion.Key] = deletion.Any(t => held.Contains(t.Id))
                ? null
                : FeatureDeletionRules.RemovedAt(deletion.Select(t => t.DeletedAt), window);
        }

        return dates;
    }

    /// <summary>Of the given features, the ones that are never removed as things stand.</summary>
    public static async Task<HashSet<Guid>> HeldAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> featureIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var ids = featureIds.Distinct().ToArray();
        var held = new HashSet<Guid>();
        if (ids.Length == 0)
        {
            return held;
        }

        var past = db.Features.IgnoreQueryFilters();
        var above = db.FeatureAncestors.IgnoreQueryFilters().Where(a => ids.Contains(a.FeatureId));

        // Protection, off the roots as well as the derived flag: the flag alone is what a row that
        // was missed by a recomputation would get wrong, and there is no second chance here.
        held.UnionWith(await past
            .Where(f => ids.Contains(f.Id) && (f.LocationProtected || f.IsProtectedEffective))
            .Select(f => f.Id).ToListAsync(ct));
        held.UnionWith(await above
            .Where(a => past.Any(f => f.Id == a.AncestorId && f.LocationProtected))
            .Select(a => a.FeatureId).ToListAsync(ct));

        // A rule refusing somebody a cave carries to the documents about it.
        held.UnionWith(await above
            .Where(a => past.Any(f => f.Id == a.AncestorId && f.Kind == FeatureKind.Cave)
                && db.AccessEntries.Any(e => e.ScopeFeatureId == a.AncestorId
                    && e.Domain == AccessDomain.Features
                    && e.ScopeKind == AccessScopeKind.Object
                    && e.Effect == AccessEffect.Deny))
            .Select(a => a.FeatureId).ToListAsync(ct));

        var locating = db.FeatureLinks.IgnoreQueryFilters()
            .Where(l => db.LinkKinds.Any(k => k.Id == l.LinkKindId && k.Locating));
        var guarded = past.Where(f => f.LocationProtected || f.IsProtectedEffective);
        held.UnionWith(await locating
            .Where(l => ids.Contains(l.FromId) && guarded.Any(f => f.Id == l.ToId))
            .Select(l => l.FromId).ToListAsync(ct));
        held.UnionWith(await locating
            .Where(l => ids.Contains(l.ToId) && guarded.Any(f => f.Id == l.FromId))
            .Select(l => l.ToId).ToListAsync(ct));

        // Deleted ones count for the phone's rows: they are still there, and refuse the removal.
        held.UnionWith(await db.RasterMaps.IgnoreQueryFilters()
            .Where(m => ids.Contains(m.CaveFeatureId)).Select(m => m.CaveFeatureId).ToListAsync(ct));
        held.UnionWith(await db.TripRecordings.IgnoreQueryFilters()
            .Where(r => ids.Contains(r.CaveFeatureId)).Select(r => r.CaveFeatureId).ToListAsync(ct));
        held.UnionWith(await db.TripRecordingPoints.IgnoreQueryFilters()
            .Where(p => p.PlaceFeatureId != null && ids.Contains(p.PlaceFeatureId.Value))
            .Select(p => p.PlaceFeatureId!.Value).ToListAsync(ct));
        held.UnionWith(await db.PipelineProjects.IgnoreQueryFilters()
            .Where(p => ids.Contains(p.CaveFeatureId)).Select(p => p.CaveFeatureId).ToListAsync(ct));
        held.UnionWith(await db.PipelineSlots.IgnoreQueryFilters()
            .Where(s => ids.Contains(s.CaveFeatureId)).Select(s => s.CaveFeatureId).ToListAsync(ct));
        held.UnionWith(await db.SurveyUploads.IgnoreQueryFilters()
            .Where(u => ids.Contains(u.CaveFeatureId)
                && (u.Status == SurveyUploadStatus.Queued || u.Status == SurveyUploadStatus.Running))
            .Select(u => u.CaveFeatureId).ToListAsync(ct));
        return held;
    }
}
