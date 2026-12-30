// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>What a public read of a share is answered: the one not-found, or the share.</summary>
public enum ShareAnswer
{
    NotFound,
    Open,
}

/// <summary>A share that is open to the public, with the caves' names and the files it serves now.</summary>
/// <param name="Fixed">The version it is fixed to; null for one that follows what is published now.</param>
public sealed record OpenShare(
    PipelineShare Share,
    IReadOnlyList<string> CaveNames,
    IReadOnlyList<OpenShareItem> Items,
    ShareVersion? Fixed);

/// <summary>The published version a share is fixed to.</summary>
/// <param name="NewerExists">Whether what is published now, for a target the share lists, is of a later release.</param>
public sealed record ShareVersion(int PublicationNumber, int ReleaseNumber, DateTimeOffset PublishedAt, bool NewerExists);

/// <summary>What an account lacks to answer for sharing the files of protected caves.</summary>
public enum ProtectedCaveStanding
{
    /// <summary>Nothing: it reads each cave, sees exactly where it is, and may share it.</summary>
    Holds,

    /// <summary>It does not read one of them, or may not see exactly where it is.</summary>
    CannotPlace,

    /// <summary>It may not share one of them.</summary>
    CannotShare,
}

/// <summary>The confirmation of a share's protected caves, as it stands after it was looked at again.</summary>
/// <param name="Caves">The caves it stands for: the ones it named, less those found unprotected since.</param>
/// <param name="By">Who gave it; null when nobody did, or that account is gone.</param>
/// <param name="At">When it was given; null when it stands for no cave.</param>
/// <param name="LapsedAt">When whoever gave it was found without one of the rights it needs.</param>
/// <param name="Holder">That account as the access rules see it now, holding every right it needs; null when it does not count.</param>
public sealed record ShareConfirmation(
    IReadOnlyList<Guid> Caves, Guid? By, DateTimeOffset? At, DateTimeOffset? LapsedAt, AccessContext? Holder)
{
    /// <summary>No confirmation at all.</summary>
    public static readonly ShareConfirmation None = new([], null, null, null, null);
}

/// <summary>One file a share serves now: the newest published file of its output, or the one of the version it is fixed to.</summary>
public sealed record OpenShareItem(
    PipelineShareItem Item,
    PipelineReleaseOutput File,
    int ReleaseNumber,
    int PublicationNumber,
    DateTimeOffset PublishedAt,
    PublishedFile Published);

/// <summary>One item's state, for the people who manage the share.</summary>
public sealed record ShareItemJudgement(PipelineShareItem Item, string State, OpenShareItem? Resolved);

/// <summary>A share's state as the gate's own steps give it, with each item's.</summary>
/// <param name="PublishedSinceOpenedAt">
/// For a share that was opened, when the newest of the files it serves now that a full administrator
/// did not look at was published; null when it serves only files that were looked at.
/// </param>
/// <param name="Fixed">The version the share is fixed to; null for one that follows what is published now.</param>
/// <param name="Confirmation">The confirmation of its protected caves as it stands now.</param>
/// <param name="Caves">
/// Every cave its state may rest on: the ones the repository is linked to, the ones it was confirmed
/// for, and the ones its files were made over. A caller who may not see one of them is not told which
/// of the caves' rules closed it.
/// </param>
public sealed record ShareJudgement(
    string State,
    IReadOnlyList<ShareItemJudgement> Items,
    OpenShare? Open,
    DateTimeOffset? PublishedSinceOpenedAt,
    ShareVersion? Fixed,
    ShareConfirmation Confirmation,
    IReadOnlyList<Guid> Caves);

/// <summary>
/// The one place that decides whether a share answers the public, read at every request of its page
/// and of each of its files. Every failure is the same not-found, whatever step it failed.
/// </summary>
/// <remarks>
/// <para>
/// What it knows about caves is the caves the repository is bound to — now, when the share was
/// confirmed, and when each file was published. Each of them must still exist and be publishable by
/// both facts of location protection, its own derived mark and the walk over its ancestors; a cave in
/// the bin or purged for good is not publishable, because nobody can say any more whose passages the
/// files show. It does not look at what the files draw.
/// </para>
/// <para>
/// A cave that is there and not publishable — its location is protected — passes only on a
/// confirmation that named it, given by somebody who still reads the cave, sees exactly where it is
/// and may share it, each asked at every read, whatever else keeps the share closed, and every few
/// minutes when nobody reads it (<see cref="ReviewAllAsync"/>). The first look that finds one of those
/// rights gone writes that down, and the share stays closed until it is confirmed again: a right given
/// back later does not open to the public what was closed. The same look takes a cave found
/// unprotected out of the confirmation, so protecting it again asks for a new one. A locked account
/// closes the share as well and is not written down, because a stranger typing wrong passwords locks
/// one.
/// </para>
/// <para>
/// A file made over a cave the repository is no longer bound to — an older version, or one published
/// before the unbinding — is served only when the share was confirmed for that cave too.
/// </para>
/// <para>
/// An item whose output is written into things of the cave — a document, a model, a sheet — is
/// served only while each of them still holds the file last published into it. Somebody who
/// replaces or deletes the cave's document takes it out of the share: that is the remedy a person who
/// may edit the cave has, and they need not know the share exists.
/// </para>
/// <para>
/// No timing promise is made: the steps cost different amounts. The rate limits and the length of the
/// token are what stand against guessing.
/// </para>
/// </remarks>
public sealed class PipelineShareGate(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    PipelineArtefactStore store,
    IEnumerable<ISlotWriter> writers,
    IOptionsMonitor<PipelineOptions> options,
    TimeProvider clock)
{
    private readonly Dictionary<PipelineSlotRole, ISlotWriter> byRole =
        writers.GroupBy(w => w.Role).ToDictionary(g => g.Key, g => g.Last());

    /// <summary>Whether the public may read any share at all: the pipeline feature and sharing are both on.</summary>
    public bool SwitchedOn => options.CurrentValue is { Enabled: true, PublicSharing: true };

    /// <summary>The share a token opens, or not found — the same answer for every reason.</summary>
    public async Task<(ShareAnswer Answer, OpenShare? Share)> ResolveAsync(string? token, CancellationToken ct)
    {
        if (!SwitchedOn || !PipelineShareRules.IsPlausible(token))
        {
            return (ShareAnswer.NotFound, null);
        }

        var hash = PipelineShareRules.TokenHash(token!);
        var share = await db.PipelineShares.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (share is null)
        {
            return (ShareAnswer.NotFound, null);
        }

        var judgement = await JudgeAsync(share, ct);
        return judgement is { State: PipelineShareStates.Open, Open: { } open }
            ? (ShareAnswer.Open, open)
            : (ShareAnswer.NotFound, null);
    }

    /// <summary>
    /// The state of one share and of each of its items, computed by the steps the public read takes,
    /// so the card and the public route cannot disagree.
    /// </summary>
    public async Task<ShareJudgement> JudgeAsync(PipelineShare share, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(share);
        var items = await db.PipelineShareItems.AsNoTracking()
            .Where(i => i.PipelineShareId == share.Id)
            .OrderBy(i => i.Position)
            .ToListAsync(ct);
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == share.PipelineProjectId, ct);
        if (project is null)
        {
            return new ShareJudgement(
                PipelineShareStates.Withdrawn,
                [.. items.Select(i => new ShareItemJudgement(i, PipelineShareItemStates.NotPublished, null))],
                null, null, null, ShareConfirmation.None, []);
        }

        // Before anything that may keep the share closed for another reason, so that a right lost and
        // given back meanwhile is not missed.
        var confirmation = await ReviewAsync(share, ct);
        var live = (await PipelineReleases.LiveAsync(db, project.Id, ct)).ToDictionary(t => t.TargetId, StringComparer.Ordinal);
        var judged = await JudgeItemsAsync(project, confirmation, items, live, ct);
        var bound = await PipelineCaves.UnfilteredAsync(db, project, ct);
        var linked = await PipelineShareCaves.LinkedAsync(db, project, ct);
        var served = judged.Where(i => i.Resolved is not null).Select(i => i.Resolved!.PublicationNumber).Distinct().ToList();
        var held = (await PipelineShareCaves.HeldAsync(db, project.Id, served, ct)).Values.SelectMany(c => c).Distinct().ToList();
        var state = await StateAsync(share, project, confirmation, new CavesNow(bound, linked, held), judged, ct);
        IReadOnlyList<Guid> caves = [.. linked.Union(share.CoveredCaves).Union(held).Union(share.HeldCaves).Union(share.ProtectedCaves)];
        var since = PublishedSinceOpened(share, judged);
        var version = await FixedVersionAsync(items, live, ct);
        if (state.State != PipelineShareStates.Open)
        {
            return new ShareJudgement(state.State, judged, null, since, version, confirmation, caves);
        }

        var open = new OpenShare(
            share,
            state.CaveNames,
            [.. judged.Where(j => j.Resolved is not null).Select(j => j.Resolved!)],
            version);
        return new ShareJudgement(PipelineShareStates.Open, judged, open, since, version, confirmation, caves);
    }

    /// <summary>
    /// Of <paramref name="caveIds"/>, the caves that are there and whose location is protected — the
    /// ones a confirmation has to name. A cave in the bin or gone is not one of them: no confirmation
    /// opens a share over it.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ProtectedAsync(IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caveIds);
        var asked = caveIds.Distinct().ToList();
        var present = await db.Features.AsNoTracking()
            .Where(f => asked.Contains(f.Id) && f.Kind == FeatureKind.Cave)
            .Select(f => f.Id)
            .ToListAsync(ct);
        var publishable = await FeaturePublication.PublishableCaveIdsAsync(db, protection, present, ct);
        return [.. asked.Where(id => present.Contains(id) && !publishable.Contains(id))];
    }

    /// <summary>
    /// Whether <paramref name="ctx"/> may answer for sharing the files of <paramref name="caveIds"/>:
    /// the one definition the act of confirming and every public read ask. A cave in the bin is
    /// nobody's to answer for.
    /// </summary>
    public Task<ProtectedCaveStanding> StandingAsync(AccessContext? ctx, IReadOnlyCollection<Guid> caveIds, CancellationToken ct) =>
        StandingAsync(ctx, db.Features.AsNoTracking(), caveIds, ct);

    private async Task<ProtectedCaveStanding> StandingAsync(
        AccessContext? ctx, IQueryable<Feature> features, IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caveIds);
        foreach (var caveId in caveIds)
        {
            var cave = await features.FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (cave is null
                || (!await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct) && !await OnlyAudienceUnknownAsync(ctx, cave, ct)))
            {
                return ProtectedCaveStanding.CannotPlace;
            }

            if (!(await access.DecideAsync(ctx, AccessAction.Share, cave, ct)).Allowed)
            {
                return ProtectedCaveStanding.CannotShare;
            }
        }

        return ProtectedCaveStanding.Holds;
    }

    /// <summary>
    /// Whether all that is missing to place a cave in the bin is an audience nobody can judge: a cave
    /// put in the bin with what contains it takes no audience from there while it is in the bin, so an
    /// account that reads it by that audience alone reads it again when both come back. No rule and no
    /// ownership is unknown this way, nor is the exact location.
    /// </summary>
    private async Task<bool> OnlyAudienceUnknownAsync(AccessContext? ctx, Feature cave, CancellationToken ct) =>
        cave.DeletedAt is not null
        && (await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Source == AccessDecisionSource.DefaultDeny
        && await SurveyModelVisibility.LocationOpenAsync(protection, ctx, cave.Id, ct)
        && await db.Features.IgnoreQueryFilters().AnyAsync(f => cave.AncestorIds.Contains(f.Id) && f.Id != cave.Id && f.DeletedAt != null, ct);

    /// <summary>
    /// Looks again at the confirmation of every share of the installation that is neither withdrawn
    /// nor ended, as a read of each would, also while sharing is switched off. Answers how many it
    /// looked at.
    /// </summary>
    /// <remarks>
    /// A read looks at one share. Between two reads a right could be taken away and given back, or a
    /// cave unprotected and protected again, with nobody the wiser; this bounds how long that can go
    /// unseen.
    /// </remarks>
    public async Task<int> ReviewAllAsync(CancellationToken ct)
    {
        var shares = await db.PipelineShares.AsNoTracking()
            .Where(s => s.RevokedAt == null && s.ProtectedAcknowledgedAt != null && s.ProtectedLapsedAt == null)
            .OrderBy(s => s.Id)
            .ToListAsync(ct);
        foreach (var share in shares)
        {
            await ReviewAsync(share, ct);
        }

        return shares.Count;
    }

    /// <summary>
    /// The share's confirmation as it stands now, with what this look found written down: a cave it
    /// named that is not protected any more is taken out of it, and one of the rights it needs gone
    /// makes it lapse.
    /// </summary>
    /// <remarks>
    /// What closes the share by itself and may pass — the account locked, a cave in the bin, the
    /// installation's longest life — makes nothing lapse, and hides nothing either: the rights are
    /// asked all the same, or one taken away and given back meanwhile would go unseen. Only a share
    /// that cannot come back, withdrawn or past its own end, is passed by.
    /// </remarks>
    private async Task<ShareConfirmation> ReviewAsync(PipelineShare share, CancellationToken ct)
    {
        if (share.ProtectedAcknowledgedAt is not { } at || share.ProtectedCaves.Length == 0)
        {
            return ShareConfirmation.None;
        }

        var asWritten = new ShareConfirmation(share.ProtectedCaves, share.ProtectedAcknowledgedBy, at, share.ProtectedLapsedAt, null);
        var now = clock.GetUtcNow();
        if (share.ProtectedLapsedAt is not null
            || !PipelineShareRules.Live(share.RevokedAt, share.ExpiresAt, share.CreatedAt, maxLifetimeDays: 0, now))
        {
            return asWritten;
        }

        var known = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => share.ProtectedCaves.Contains(f.Id) && f.Kind == FeatureKind.Cave)
            .Select(f => new { f.Id, InBin = f.DeletedAt != null })
            .ToListAsync(ct);
        var stillProtected = await ProtectedAsync([.. known.Where(c => !c.InBin).Select(c => c.Id)], ct);
        Guid[] unprotected = [.. known.Where(c => !c.InBin && !stillProtected.Contains(c.Id)).Select(c => c.Id)];
        Guid[] named = [.. share.ProtectedCaves.Except(unprotected)];
        if (named.Length < share.ProtectedCaves.Length)
        {
            var by = named.Length > 0 ? share.ProtectedAcknowledgedBy : null;
            var since = named.Length > 0 ? at : (DateTimeOffset?)null;
            await Judged(share).ExecuteUpdateAsync(set => set
                .SetProperty(s => s.ProtectedCaves, named)
                .SetProperty(s => s.ProtectedAcknowledgedBy, by)
                .SetProperty(s => s.ProtectedAcknowledgedAt, since), ct);
            if (named.Length == 0)
            {
                return ShareConfirmation.None;
            }

            asWritten = asWritten with { Caves = named };
        }

        if (share.ProtectedAcknowledgedBy is not { } account)
        {
            return asWritten;
        }

        var holder = await AccessContextResolver.ResolveAsync(db, account, ct);
        Guid[] asked = [.. known.Select(c => c.Id).Except(unprotected)];
        if (await StandingAsync(holder, db.Features.AsNoTracking().IgnoreQueryFilters(), asked, ct) == ProtectedCaveStanding.Holds)
        {
            return await AccountStanding.IsOpenAsync(db, account, now, ct) ? asWritten with { Holder = holder } : asWritten;
        }

        await Judged(share).ExecuteUpdateAsync(set => set.SetProperty(s => s.ProtectedLapsedAt, now), ct);
        return asWritten with { LapsedAt = now };
    }

    /// <summary>
    /// The share's row while it still carries the confirmation this look judged: one given meanwhile
    /// is another person's word, or the same person's newer one.
    /// </summary>
    private IQueryable<PipelineShare> Judged(PipelineShare share) => db.PipelineShares
        .Where(s => s.Id == share.Id && s.ProtectedLapsedAt == null
            && s.ProtectedAcknowledgedBy == share.ProtectedAcknowledgedBy
            && s.ProtectedAcknowledgedAt == share.ProtectedAcknowledgedAt);

    /// <summary>
    /// The version the items are fixed to, with whether a later release is published now for one of
    /// their targets — said of the release, not of the publication: going back to an older one is a
    /// later publication and no newer version.
    /// </summary>
    private async Task<ShareVersion?> FixedVersionAsync(
        IReadOnlyList<PipelineShareItem> items, Dictionary<string, TargetLive> live, CancellationToken ct)
    {
        if (items.FirstOrDefault(i => i.PipelinePublicationId is not null)?.PipelinePublicationId is not { } publicationId)
        {
            return null;
        }

        var row = await (
                from p in db.PipelinePublications.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on p.PipelineReleaseId equals r.Id
                where p.Id == publicationId
                select new { p.Number, Release = r.Number, PublishedAt = p.FinishedAt ?? p.CreatedAt })
            .FirstOrDefaultAsync(ct);
        return row is null ? null : new ShareVersion(
            row.Number, row.Release, row.PublishedAt,
            items.Any(i => live.TryGetValue(i.TargetId, out var now) && now.ReleaseNumber > row.Release));
    }

    /// <summary>
    /// The mark of a share that was opened and now serves a file nobody looked at: when the newest
    /// such file was published. Computed from the hashes recorded at the last look, so it clears
    /// itself when a full administrator looks again.
    /// </summary>
    private static DateTimeOffset? PublishedSinceOpened(PipelineShare share, IReadOnlyList<ShareItemJudgement> judged)
    {
        if (share.OpenedAt is null)
        {
            return null;
        }

        var unseen = judged
            .Where(j => j.Resolved is { } r && !PipelineShareRules.SameFile(r.File.Sha256, j.Item.OpenedSha256))
            .Select(j => j.Resolved!.PublishedAt)
            .ToList();
        return unseen.Count == 0 ? null : unseen.Max();
    }

    /// <summary>
    /// The share's state over its items' judgements, in the order the card names a reason: the switch,
    /// the share's own end, the link's mode, the caves, the items, and last the opening — so a share
    /// waits for a full administrator only when nothing else keeps it closed.
    /// </summary>
    private async Task<(string State, IReadOnlyList<string> CaveNames)> StateAsync(
        PipelineShare share,
        PipelineProject project,
        ShareConfirmation confirmation,
        CavesNow now,
        IReadOnlyList<ShareItemJudgement> items,
        CancellationToken ct)
    {
        var settings = options.CurrentValue;
        if (!SwitchedOn)
        {
            return (PipelineShareStates.SwitchedOff, []);
        }

        if (share.RevokedAt is not null)
        {
            return (PipelineShareStates.Withdrawn, []);
        }

        if (!PipelineShareRules.Live(share.RevokedAt, share.ExpiresAt, share.CreatedAt, settings.EffectivePublicSharingMaxLifetimeDays, clock.GetUtcNow()))
        {
            return (PipelineShareStates.Ended, []);
        }

        if (project.PublishMode == PipelinePublishMode.EveryBuild)
        {
            return (PipelineShareStates.ClosedAutomatic, []);
        }

        var caves = await CavesAsync(share, confirmation, now, ct);
        if (caves.State is { } closed)
        {
            return (closed, []);
        }

        if (!items.Any(i => i.Resolved is not null))
        {
            return (PipelineShareStates.Empty, []);
        }

        if (!PipelineShareRules.Opened(share.OpenedAt))
        {
            return (PipelineShareStates.WaitingForAdministrator, []);
        }

        return (PipelineShareStates.Open, caves.Names);
    }

    /// <summary>The caves a share is judged by: bound now, linked now, and those its served files were made over.</summary>
    private sealed record CavesNow(IReadOnlyList<Guid> Bound, IReadOnlyList<Guid> Linked, IReadOnlyList<Guid> Held);

    /// <summary>
    /// The caves' step: every cave the repository is linked to now, every cave the share was confirmed
    /// for, and every cave a served file was made over — each existing, the first two lists the same
    /// set, none in the third that was not confirmed, and all publishable or confirmed though
    /// protected. Null state when they pass, with the names of the caves the repository is bound to:
    /// a cave linked in another way is not named to the public.
    /// </summary>
    private async Task<(string? State, IReadOnlyList<string> Names)> CavesAsync(
        PipelineShare share, ShareConfirmation confirmation, CavesNow now, CancellationToken ct)
    {
        var all = now.Linked.Concat(share.CoveredCaves).Concat(now.Held).Distinct().ToList();

        // An id that names no cave — purged for good, or a binding whose cave is gone — fails the
        // step, and so does a cave in the bin: neither may be named, and nobody can say any more
        // whose passages the files show. They are never filtered out before the judgement.
        var present = await db.Features.AsNoTracking()
            .Where(f => all.Contains(f.Id) && f.Kind == FeatureKind.Cave)
            .Select(f => new { f.Id, f.Name })
            .ToListAsync(ct);
        if (all.Contains(PipelineCaves.GoneCave) || present.Count != all.Count)
        {
            return (PipelineShareStates.ClosedCaveGone, []);
        }

        if (!PipelineShareRules.SameCaves(now.Linked, share.CoveredCaves)
            || now.Held.Except(share.CoveredCaves).Except(share.HeldCaves).Any())
        {
            return (PipelineShareStates.ClosedCavesChanged, []);
        }

        var protectedCaves = await ProtectedAsync(all, ct);
        if (!PipelineShareRules.ConfirmationNames(protectedCaves, confirmation.At, confirmation.Caves))
        {
            return (PipelineShareStates.ClosedProtected, []);
        }

        if (protectedCaves.Count > 0 && confirmation.Holder is null)
        {
            return (PipelineShareStates.ClosedConfirmationLapsed, []);
        }

        var names = present.ToDictionary(c => c.Id, c => c.Name ?? string.Empty);
        return (null, [.. now.Bound.Select(id => names[id])]);
    }

    /// <summary>Each item, judged: published, shareable now, and still shown by the cave.</summary>
    private async Task<IReadOnlyList<ShareItemJudgement>> JudgeItemsAsync(
        PipelineProject project,
        ShareConfirmation confirmation,
        IReadOnlyList<PipelineShareItem> items,
        Dictionary<string, TargetLive> live,
        CancellationToken ct)
    {
        var judged = new List<ShareItemJudgement>(items.Count);
        var available = new Dictionary<Guid, bool>();
        foreach (var item in items)
        {
            var (state, resolved) = await ItemStateAsync(project, confirmation, item, live, available, ct);
            judged.Add(new ShareItemJudgement(item, state, resolved));
        }

        return judged;
    }

    private async Task<(string State, OpenShareItem? Resolved)> ItemStateAsync(
        PipelineProject project,
        ShareConfirmation confirmation,
        PipelineShareItem item,
        Dictionary<string, TargetLive> live,
        Dictionary<Guid, bool> available,
        CancellationToken ct)
    {
        var published = item.PipelinePublicationId is { } fixedTo
            ? await PipelineReleases.FileInPublicationAsync(db, project.Id, fixedTo, item.TargetId, item.OutputId, ct)
            : await NewestAsync(project, item, live, ct);
        if (published is not { PublicationNumber: { } publicationNumber })
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        // A release's outputs are build outputs by construction — they are taken from a build's
        // artefacts of that kind — so no other kind of file can be named here.
        var file = published.File;
        if (!PublicOutputs.Shareable(file.Export, file.Path))
        {
            return (PipelineShareItemStates.NotShareable, null);
        }

        if (!available.TryGetValue(published.Release.Id, out var whole))
        {
            whole = (await PipelineReleasesSql.FilesAvailableAsync(db, [published.Release.Id], ct)).Contains(published.Release.Id);
            available[published.Release.Id] = whole;
        }

        if (!whole || !store.Holds(file.Sha256, file.SizeBytes))
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        var publication = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == project.Id && p.Stage == PipelineStageNames.Live && p.Number == publicationNumber)
            .Select(p => new { p.Id, p.Status, PublishedAt = p.FinishedAt ?? p.CreatedAt })
            .FirstOrDefaultAsync(ct);
        if (publication is not { Status: PipelinePublicationStatus.Applied })
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        if (!await StillShownAsync(project, confirmation, item, publication.Id, ct))
        {
            return (PipelineShareItemStates.ChangedByHand, null);
        }

        return (PipelineShareItemStates.Resolves, new OpenShareItem(
            item, file, published.Release.Number, publicationNumber, publication.PublishedAt, published));
    }

    /// <summary>What is published of a following item's output now; null when its target's Live release has no such output.</summary>
    private async Task<PublishedFile?> NewestAsync(
        PipelineProject project, PipelineShareItem item, Dictionary<string, TargetLive> live, CancellationToken ct)
    {
        if (!live.TryGetValue(item.TargetId, out var target))
        {
            return null;
        }

        // An output the target's Live release no longer has — renamed or removed in the file — is no
        // longer published, whatever an older publication left as a download.
        var inLive = await db.PipelineReleaseOutputs.AsNoTracking()
            .AnyAsync(o => o.PipelineReleaseId == target.ReleaseId && o.TargetId == item.TargetId && o.OutputId == item.OutputId, ct);
        return inLive ? await PipelineReleases.PublishedFileAsync(db, project.Id, item.TargetId, item.OutputId, ct) : null;
    }

    /// <summary>
    /// Whether the caves still show the item's file: every thing of a cave the publication wrote it
    /// into — a document, a model, a sheet, or two of them — has to be there, out of the bin, and hold
    /// the file last published into it. An output with no such thing is served as published.
    /// </summary>
    /// <remarks>
    /// The things are the ones the publication's own rows name, not the ones the target is written
    /// into now: a target bound to another cave since writes there, and the older version is still the
    /// first cave's document, whose people take it out by replacing or deleting it. Later publications
    /// may have written into the same thing, so it need not hold this very file; but a replacing or
    /// deleting that one of them wrote over still took this version out. For an item that follows the
    /// newest, the things its output is written into now are asked too.
    /// </remarks>
    private async Task<bool> StillShownAsync(
        PipelineProject project, ShareConfirmation confirmation, PipelineShareItem item, Guid publicationId, CancellationToken ct)
    {
        var rows = await db.PipelinePublicationOutputs.AsNoTracking()
            .Where(o => o.PipelinePublicationId == publicationId && o.TargetId == item.TargetId && o.OutputId == item.OutputId
                && o.Role != PipelineSlotRole.Download)
            .ToListAsync(ct);
        rows.RemoveAll(o => !PipelineShareRules.WasPublished(o.Outcome));
        var written = rows.Select(o => o.PipelineSlotId).Distinct().ToList();
        if (written.Contains(null))
        {
            return false;
        }

        var follows = item.PipelinePublicationId is null;
        var slots = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == project.Id && (written.Contains(s.Id)
                || (follows && s.TargetId == item.TargetId && s.OutputId == item.OutputId && s.RetiredAt == null)))
            .OrderBy(s => s.Id)
            .ToListAsync(ct);
        foreach (var slot in slots.Where(s => s.Role != PipelineSlotRole.Download))
        {
            if (!await ShowsAsync(slot, confirmation, ct))
            {
                return false;
            }
        }

        return follows || await UntouchedSinceAsync(publicationId, rows, slots, ct);
    }

    /// <summary>
    /// Whether the things a publication wrote are the ones their slots still name, and nobody changed
    /// one by hand before a later publication wrote into it. A thing deleted, or its file replaced, is
    /// a person taking the version out, and what somebody publishes afterwards is not that person's
    /// word for the older version.
    /// </summary>
    private async Task<bool> UntouchedSinceAsync(
        Guid publicationId, IReadOnlyList<PipelinePublicationOutput> rows, IReadOnlyList<PipelineSlot> slots, CancellationToken ct)
    {
        var publication = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.Id == publicationId)
            .Select(p => new { p.PipelineProjectId, p.Number, p.Result })
            .FirstAsync(ct);
        var made = PublicationResult.Parse(publication.Result).Actions;
        foreach (var row in rows)
        {
            var role = PublicationResult.RoleName(row.Role);
            var slot = slots.FirstOrDefault(s => s.Id == row.PipelineSlotId);
            var entity = made.FirstOrDefault(a => a.Target == row.TargetId && a.Output == row.OutputId && a.Role == role)?.EntityId;
            if (entity is null || slot is null || SlotEntity(slot) != entity)
            {
                return false;
            }

            var byHand = JsonSerializer.Serialize(new { actions = new[] { new { target = row.TargetId, output = row.OutputId, role, changedByHand = true } } });
            var later = await (
                    from p in db.PipelinePublications.AsNoTracking()
                    where p.PipelineProjectId == publication.PipelineProjectId && p.Stage == PipelineStageNames.Live
                        && p.Number > publication.Number && p.Status == PipelinePublicationStatus.Applied
                    join o in db.PipelinePublicationOutputs.AsNoTracking() on p.Id equals o.PipelinePublicationId
                    where o.PipelineSlotId == slot.Id
                    orderby p.Number
                    select new { o.Outcome, o.Sha256, ByHand = EF.Functions.JsonContains(p.Result, byHand) })
                .ToListAsync(ct);
            var holds = row.Sha256;
            foreach (var next in later.Where(n => PipelineShareRules.WasPublished(n.Outcome)))
            {
                // A thing found holding the new file already, when the last publication had left another
                // in it: a person put it there, and the result says "unchanged" and no more.
                var putThere = next.Outcome == PipelinePublishOutcome.Unchanged
                    && !string.Equals(next.Sha256, holds, StringComparison.OrdinalIgnoreCase);
                if (next.ByHand || putThere)
                {
                    return false;
                }

                holds = next.Sha256;
            }
        }

        return true;
    }

    private static Guid? SlotEntity(PipelineSlot slot) => slot.Role switch
    {
        PipelineSlotRole.Model => slot.SurveyModelId,
        PipelineSlotRole.Document => slot.DocumentId,
        PipelineSlotRole.MapSheet => slot.GeoreferencedMapId,
        PipelineSlotRole.VectorLayer => slot.GeofileId,
        _ => null,
    };

    /// <summary>Whether one thing of a cave is there, holds the file last published into it, and may be read by the public.</summary>
    private async Task<bool> ShowsAsync(PipelineSlot slot, ShareConfirmation confirmation, CancellationToken ct)
    {
        if (!byRole.TryGetValue(slot.Role, out var writer))
        {
            return false;
        }

        var facts = await writer.FactsAsync(slot, forUpdate: false, ct);
        if (!facts.EntityThere || facts.LastSha256 is null
            || !string.Equals(facts.CurrentSha256, facts.LastSha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (slot.Role == PipelineSlotRole.VectorLayer)
        {
            return facts.EntityId is { } layerId && await ShowsLayerAsync(layerId, confirmation, ct);
        }

        if (slot.Role != PipelineSlotRole.MapSheet)
        {
            return true;
        }

        // A sheet is answered through the one reader that withholds a sheet tied to a protected cave:
        // as nobody may read it, or, for a cave the confirmation named, as the person who gave it may.
        if (facts.EntityId is not { } mapId)
        {
            return false;
        }

        if (await GeoreferencedMapReads.FindAsync(db, protection, null, mapId, tracked: false, ct) is not null)
        {
            return true;
        }

        return confirmation.Holder is { } holder
            && await GeoreferencedMapReads.FindAsync(db, protection, holder, mapId, tracked: false, ct) is { CaveFeatureId: { } cave }
            && confirmation.Caves.Contains(cave);
    }

    /// <summary>
    /// A layer is answered as a sheet is, through its own reader, for every cave it may draw: as nobody may
    /// be shown it, or, when the confirmation named each of them that is protected, as the person who gave it may.
    /// </summary>
    private async Task<bool> ShowsLayerAsync(Guid layerId, ShareConfirmation confirmation, CancellationToken ct)
    {
        if (await GeofileReads.FindAsync(db, protection, null, layerId, tracked: false, ct) is not null)
        {
            return true;
        }

        if (confirmation.Holder is not { } holder
            || await GeofileReads.FindAsync(db, protection, holder, layerId, tracked: false, ct) is null)
        {
            return false;
        }

        var caves = (await GeofileReads.CavesOfAsync(db, [layerId], ct)).Values.SelectMany(c => c).Distinct().ToList();
        return (await VectorLayerSlotWriter.ProtectedAsync(db, protection, caves, ct)).All(confirmation.Caves.Contains);
    }
}
