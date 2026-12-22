// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// A link's rights asked for an account that is not the caller — what the git server lets each
/// person do is what the API would answer the same person that minute.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="OfAsync"/> asks the evaluator the slice's own helper asks, right by right, with the
/// cave's Write where changing the source needs it. It does not ask the floor: on the git server
/// the floor is asked per repository, over every cave the repository ever held, by
/// <see cref="PlacesAllAsync"/>.
/// </para>
/// <para>
/// A lock does not change the answer: an account locked for a while keeps its standing, and the
/// git server refuses it by its sign-in instead.
/// </para>
/// </remarks>
public sealed class PipelineLinkRights(SilexGisDbContext db, IAccessService access, FeatureProtection protection)
{
    /// <summary>What <paramref name="accountId"/> holds on <paramref name="project"/>; null when there is no such account.</summary>
    public async Task<GitLinkStanding?> OfAsync(Guid accountId, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == accountId, ct))
        {
            return null;
        }

        var ctx = await AccessContextResolver.ResolveAsync(db, accountId, ct);
        return await OfAsync(ctx, project, ct);
    }

    /// <summary>What the account of <paramref name="ctx"/> holds on <paramref name="project"/>.</summary>
    public async Task<GitLinkStanding> OfAsync(AccessContext ctx, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        var held = await access.EffectiveAsync(ctx, project, ct);
        bool Holds(PipelineRight right) => (held & PipelineProjectRules.ActionFor(right)) == PipelineProjectRules.ActionFor(right);

        var editSource = Holds(PipelineRight.EditSource);
        if (editSource && PipelineProjectRules.NeedsCaveWrite(PipelineRight.EditSource))
        {
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
            editSource = cave is not null && (await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed;
        }

        return new GitLinkStanding(Holds(PipelineRight.See), Holds(PipelineRight.Logs), editSource, Draft: false);
    }

    /// <summary>
    /// Whether the account sees the exact position of every one of <paramref name="caveIds"/> —
    /// the floor a link's notices are held to, asked cave by cave. Bin or no bin: a repository's
    /// history keeps a cave's surveys whether the cave is in the bin or not, so whoever placed it
    /// before still does, and whoever did not still does not. A cave gone for good is placed by
    /// nobody: the repository stays closed until an administrator takes it out of the set.
    /// </summary>
    public async Task<bool> PlacesAllAsync(Guid accountId, IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caveIds);
        var ctx = await AccessContextResolver.ResolveAsync(db, accountId, ct);
        return await PlacesAllAsync(ctx, caveIds, ct);
    }

    /// <summary><see cref="PlacesAllAsync(Guid, IReadOnlyCollection{Guid}, CancellationToken)"/> for an account already resolved.</summary>
    public async Task<bool> PlacesAllAsync(AccessContext ctx, IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(caveIds);
        foreach (var caveId in caveIds.Distinct())
        {
            if (!await PlacesAsync(ctx, caveId, ct))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the account sees the exact position of the one cave.</summary>
    public async Task<bool> PlacesAsync(AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // Read past the bin's filter: the bin changes nothing of who may see where a cave is.
        var cave = await db.Features.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
        return cave is not null && await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct);
    }
}
