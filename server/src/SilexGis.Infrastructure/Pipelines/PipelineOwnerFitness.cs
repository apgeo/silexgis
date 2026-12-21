// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>Whether an account could own a linked repository and build it, and if not, the first reason why not.</summary>
public enum PipelineOwnerVerdict
{
    /// <summary>It could: automatic builds may act as it.</summary>
    Fit,

    /// <summary>The account is gone or locked.</summary>
    Inactive,

    /// <summary>The account cannot place one of the caves the link covers exactly, or one of them is gone or in the bin.</summary>
    CannotPlaceCave,

    /// <summary>The account would not hold Execute on the link even as its owner: a rule denies it.</summary>
    ExecuteDenied,
}

/// <summary>
/// Whether an account could be a linked repository's owner and build it by hand now: the one
/// definition, asked by the branch watch before every look at a watched link and by every route
/// that hands a link over, so the request path and the background path cannot disagree.
/// </summary>
/// <remarks>
/// <para>
/// In order: the account is open; it places every cave the link covers exactly; and it would hold
/// Execute on the link as its owner. Write on the cave is not asked: a build changes nothing a
/// reader of the cave sees, and whoever publishes it is asked for that themselves. The last is asked with the candidate put in the owner's place, so for the
/// present owner it is the plain question, and for somebody a link is being handed to it is "does
/// any rule deny them Execute" — ownership gives every other reason to hold it.
/// </para>
/// <para>
/// The reason is written to the server's log and kept from every client: telling a manager why a
/// hand-over was refused would tell them about another account's rights.
/// </para>
/// </remarks>
public sealed class PipelineOwnerFitness(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    TimeProvider clock,
    ILogger<PipelineOwnerFitness> logger)
{
    /// <summary>Whether <paramref name="userId"/> could own <paramref name="project"/> and build it.</summary>
    public Task<PipelineOwnerVerdict> CheckAsync(PipelineProject project, Guid userId, CancellationToken ct) =>
        CheckAsync(project, userId, covered: null, ct);

    /// <summary>
    /// <see cref="CheckAsync(PipelineProject, Guid, CancellationToken)"/> as if the link covered
    /// <paramref name="covered"/> — for a change of its bindings being decided before it is saved.
    /// </summary>
    public async Task<PipelineOwnerVerdict> CheckAsync(
        PipelineProject project, Guid userId, IReadOnlyCollection<Guid>? covered, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var verdict = await DecideAsync(project, userId, covered, ct);
        if (verdict != PipelineOwnerVerdict.Fit)
        {
            logger.LogInformation(
                "Account {UserId} could not own pipeline project {ProjectId}: {Reason}", userId, project.Id, verdict);
        }

        return verdict;
    }

    private async Task<PipelineOwnerVerdict> DecideAsync(
        PipelineProject project, Guid userId, IReadOnlyCollection<Guid>? covered, CancellationToken ct)
    {
        if (!await AccountStanding.IsOpenAsync(db, userId, clock.GetUtcNow(), ct))
        {
            return PipelineOwnerVerdict.Inactive;
        }

        var ctx = await AccessContextResolver.ResolveAsync(db, userId, ct);

        // Read through the ordinary filters: a cave in the bin is placed by nobody, so a link
        // to one builds for nobody.
        foreach (var caveId in covered ?? await PipelineCaves.CoveredAsync(db, project, ct))
        {
            var cave = await db.Features.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (cave is null || !await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct))
            {
                return PipelineOwnerVerdict.CannotPlaceCave;
            }
        }

        // A copy of the link's access facts with the candidate in the owner's place — never the
        // row itself, so the question cannot write the answer it imagines into a tracked entity.
        var asOwner = new PipelineProject
        {
            Id = project.Id,
            CaveFeatureId = project.CaveFeatureId,
            Name = project.Name,
            RepositoryUrl = string.Empty,
            Branch = string.Empty,
            OwnerUserId = userId,
            CavingGroupId = project.CavingGroupId,
            Visibility = project.Visibility,
        };
        return (await access.DecideAsync(ctx, AccessAction.Execute, asOwner, ct)).Allowed
            ? PipelineOwnerVerdict.Fit
            : PipelineOwnerVerdict.ExecuteDenied;
    }
}
