// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>Whether an account may publish a linked repository's build now, and if not, the first reason why not.</summary>
public enum PublisherVerdict
{
    /// <summary>It may.</summary>
    Fit,

    /// <summary>The account is gone or locked.</summary>
    Inactive,

    /// <summary>It cannot place one of the caves the link covers exactly, or one of them is gone or in the bin.</summary>
    CannotPlaceCaves,

    /// <summary>It may not see the link.</summary>
    CannotReadLink,

    /// <summary>Nobody gave it Publish on the link.</summary>
    NotGivenPublish,

    /// <summary>It may not change a cave the publication would write.</summary>
    CannotWriteCave,
}

/// <summary>
/// Whether an account may publish a linked repository's build into the caves its targets write:
/// the one definition the publication route, the publishing job and automatic publishing ask, so
/// a person pressing the button, the job applying it later and the account automatic publishing
/// runs as are held to the same thing.
/// </summary>
/// <remarks>
/// <para>
/// In order: the account is open; it places every cave the link covers exactly — the floor every
/// question about a link starts with; it may see the link; it holds Publish on it
/// (<see cref="MayPublishAsync"/>); and it may change the cave of every target being published.
/// The first that fails is the answer. The reason is written to the server's log; a client is told
/// only that publishing is not possible for the first three, as the owner's fitness hides its
/// reason, and which right is missing for the last two, which are the caller's own.
/// </para>
/// <para>
/// What a publication writes is written in the publisher's name, and the things it writes into
/// are not asked about one by one: a slot is the link's, not the person's, so a second publisher
/// writes into the documents the first one made on the strength of Publish on the link and Write
/// on the cave alone.
/// </para>
/// </remarks>
public sealed class PublisherFitness(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    TimeProvider clock,
    ILogger<PublisherFitness> logger)
{
    /// <summary>
    /// Whether the caller holds Publish on the link. With <see cref="PipelineProjectRules.PublishNeedsEntry"/>
    /// only a rule that carries Share on the link gives it — owning the link or full administration
    /// does not; without it Publish is asked as every other right on the link is. Nothing else asks
    /// a right this way.
    /// </summary>
    public static async Task<bool> MayPublishAsync(
        IAccessService access, AccessContext? ctx, PipelineProject project, CancellationToken ct)
    {
        var action = PipelineProjectRules.ActionFor(PipelineRight.Publish);
        return PipelineProjectRules.PublishNeedsEntry
            ? (await access.DecideByEntriesAsync(ctx, action, project, ct)).Allowed
            : (await access.DecideAsync(ctx, action, project, ct)).Allowed;
    }

    /// <summary>The code a client is told for <paramref name="verdict"/>; null when the account may publish.</summary>
    public static string? CodeOf(PublisherVerdict verdict) => verdict switch
    {
        PublisherVerdict.Fit => null,
        PublisherVerdict.NotGivenPublish => PublishCodes.PublishRightRequired,
        PublisherVerdict.CannotWriteCave => PublishCodes.CaveWriteRequired,
        _ => PublishCodes.PublisherUnfit,
    };

    /// <summary>
    /// Whether <paramref name="accountId"/> may publish <paramref name="targets"/> of
    /// <paramref name="project"/> — every target the link covers when null — from
    /// <paramref name="release"/>, whose own caves it must place as well when one is given.
    /// </summary>
    public async Task<PublisherVerdict> CheckAsync(
        Guid accountId,
        PipelineProject project,
        PipelineRelease? release,
        IReadOnlyCollection<string>? targets,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var verdict = await DecideAsync(accountId, project, release, targets, writesCaves: true, ct);
        if (verdict != PublisherVerdict.Fit)
        {
            logger.LogInformation(
                "Account {UserId} may not publish pipeline project {ProjectId}: {Reason}", accountId, project.Id, verdict);
        }

        return verdict;
    }

    /// <summary>
    /// The conditions of <see cref="CheckAsync"/> that do not concern writing into the caves: an open
    /// account that places every cave the link covers, reads the link and holds Publish on it — what a
    /// public share of the link's published files asks of whoever makes or confirms it, which writes
    /// nothing into a cave.
    /// </summary>
    public Task<PublisherVerdict> CheckWithoutWritingAsync(Guid accountId, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        return DecideAsync(accountId, project, null, null, writesCaves: false, ct);
    }

    private async Task<PublisherVerdict> DecideAsync(
        Guid accountId, PipelineProject project, PipelineRelease? release, IReadOnlyCollection<string>? targets, bool writesCaves,
        CancellationToken ct)
    {
        if (!await AccountStanding.IsOpenAsync(db, accountId, clock.GetUtcNow(), ct))
        {
            return PublisherVerdict.Inactive;
        }

        var ctx = await AccessContextResolver.ResolveAsync(db, accountId, ct);
        var covered = await PipelineCaves.CoveredAsync(db, project, release?.CoveredCaves, ct);
        var caves = new Dictionary<Guid, Feature>();
        foreach (var caveId in covered)
        {
            // Read through the ordinary filters: a cave in the bin is placed by nobody.
            var cave = await db.Features.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (cave is null || !await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct))
            {
                return PublisherVerdict.CannotPlaceCaves;
            }

            caves[caveId] = cave;
        }

        if (!(await access.DecideAsync(ctx, AccessAction.Read, project, ct)).Allowed)
        {
            return PublisherVerdict.CannotReadLink;
        }

        if (!await MayPublishAsync(access, ctx, project, ct))
        {
            return PublisherVerdict.NotGivenPublish;
        }

        if (!writesCaves)
        {
            return PublisherVerdict.Fit;
        }

        // The caves written: those of the targets named, or every cave the link covers. A target
        // whose bound cave is gone writes nothing and is withheld by the plan, not refused here.
        // No target at all is a release of sources alone, all a server without a compiler records:
        // it has no target to name a cave, and its publication files the sources as a version of
        // the link's own cave — which is therefore the cave whose Write it needs.
        IEnumerable<Guid> written = covered;
        if (targets is { Count: 0 })
        {
            written = [project.CaveFeatureId];
        }
        else if (targets is not null)
        {
            var ofTargets = new List<Guid>();
            foreach (var target in targets)
            {
                if (await PipelineCaves.CaveOfTargetAsync(db, project, target, ct) is { } caveId)
                {
                    ofTargets.Add(caveId);
                }
            }

            written = ofTargets.Distinct();
        }

        foreach (var caveId in written)
        {
            var cave = caves.TryGetValue(caveId, out var known)
                ? known
                : await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (cave is null || !(await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed)
            {
                return PublisherVerdict.CannotWriteCave;
            }
        }

        return PublisherVerdict.Fit;
    }
}
