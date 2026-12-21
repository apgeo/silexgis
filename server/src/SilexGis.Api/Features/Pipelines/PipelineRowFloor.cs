// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// For one request about one link whose floor the caller passed: which of its builds, releases and
/// publications the caller may also open — each is held to the caves on its own row, for good.
/// </summary>
/// <remarks>
/// <para>
/// The link's caves are computed once, and each cave beyond them is asked of the caller once, however
/// many rows name it; a row whose own list holds nothing beyond the link's asks nothing. A list of a
/// link that publishes every build reaches hundreds of rows, and asking the link's caves again per
/// row is thousands of queries per page.
/// </para>
/// <para>
/// Whatever the link's own answer, its lists and its counts say of its rows — a number, a commit, the
/// release Live for a target, a publication under way — they say only of rows this lets through: a
/// row the caller would be told is not found is not named either.
/// </para>
/// </remarks>
internal sealed class PipelineRowFloor
{
    private readonly SilexGisDbContext db;
    private readonly IAccessService access;
    private readonly FeatureProtection protection;
    private readonly AccessContext ctx;
    private readonly Dictionary<Guid, bool> placed = [];

    private PipelineRowFloor(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, IReadOnlyList<Guid> covered)
    {
        this.db = db;
        this.access = access;
        this.protection = protection;
        this.ctx = ctx;
        Covered = covered;
    }

    /// <summary>The caves the link covers now, which the caller places.</summary>
    public IReadOnlyList<Guid> Covered { get; }

    /// <summary>The floor of <paramref name="project"/> for a caller who already passed the link's own.</summary>
    public static async Task<PipelineRowFloor> OfAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, CancellationToken ct) =>
        new(db, access, protection, ctx, await PipelineCaves.CoveredAsync(db, project, ct));

    /// <summary>Whether the caller places every cave on a row's own list that the link does not cover now.</summary>
    public async Task<bool> OpensAsync(IReadOnlyCollection<Guid>? held, CancellationToken ct)
    {
        foreach (var caveId in PipelineCaves.Beyond(Covered, held))
        {
            if (!placed.TryGetValue(caveId, out var places))
            {
                places = await PipelineAccess.PlacesAsync(db, access, protection, ctx, caveId, ct);
                placed[caveId] = places;
            }

            if (!places)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Of <paramref name="rows"/>, in their order, those the caller may open.</summary>
    public async Task<List<T>> OpenAsync<T>(IEnumerable<T> rows, Func<T, IReadOnlyCollection<Guid>?> held, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(held);
        var open = new List<T>();
        foreach (var row in rows)
        {
            if (await OpensAsync(held(row), ct))
            {
                open.Add(row);
            }
        }

        return open;
    }

    /// <summary>
    /// What is Live for each target of the link, as far as the caller may open the publication that
    /// made it so: a target Live through a publication held to a cave the caller does not place is
    /// left out, as that publication's page would be not found.
    /// </summary>
    public async Task<IReadOnlyList<TargetLive>> LiveAsync(Guid projectId, CancellationToken ct)
    {
        var live = await PipelineReleases.LiveAsync(db, projectId, ct);
        return await OpenLiveAsync(live, ct);
    }

    /// <summary>Of <paramref name="live"/>, read already, the entries whose publication the caller may open.</summary>
    public async Task<IReadOnlyList<TargetLive>> OpenLiveAsync(IReadOnlyList<TargetLive> live, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(live);
        if (live.Count == 0)
        {
            return live;
        }

        var ids = live.Select(l => l.PublicationId).Distinct().ToList();
        var lists = await db.PipelinePublications.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.CoveredCaves })
            .ToDictionaryAsync(p => p.Id, p => p.CoveredCaves, ct);
        var open = new List<TargetLive>(live.Count);
        foreach (var entry in live)
        {
            if (await OpensAsync(lists.GetValueOrDefault(entry.PublicationId), ct))
            {
                open.Add(entry);
            }
        }

        return open;
    }
}
