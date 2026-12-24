// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>What a public read of a share is answered: the one not-found, or the share.</summary>
public enum ShareAnswer
{
    NotFound,
    Open,
}

/// <summary>A share that is open to the public, with the caves' names and the files it serves now.</summary>
public sealed record OpenShare(PipelineShare Share, IReadOnlyList<string> CaveNames, IReadOnlyList<OpenShareItem> Items);

/// <summary>One file a share serves now: the newest published file of its output.</summary>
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
public sealed record ShareJudgement(
    string State, IReadOnlyList<ShareItemJudgement> Items, OpenShare? Open, DateTimeOffset? PublishedSinceOpenedAt = null);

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
/// An item whose output is written into a thing of the cave — a document, a model, a sheet — is
/// served only while that thing still holds the file the publication wrote into it. Somebody who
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
            return new ShareJudgement(PipelineShareStates.Withdrawn, [.. items.Select(i => new ShareItemJudgement(i, PipelineShareItemStates.NotPublished, null))], null);
        }

        var judged = await JudgeItemsAsync(project, items, ct);
        var state = await StateAsync(share, project, judged, ct);
        var since = PublishedSinceOpened(share, judged);
        if (state.State != PipelineShareStates.Open)
        {
            return new ShareJudgement(state.State, judged, null, since);
        }

        var open = new OpenShare(share, state.CaveNames, [.. judged.Where(j => j.Resolved is not null).Select(j => j.Resolved!)]);
        return new ShareJudgement(PipelineShareStates.Open, judged, open, since);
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
        PipelineShare share, PipelineProject project, IReadOnlyList<ShareItemJudgement> items, CancellationToken ct)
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

        var caves = await CavesAsync(share, project, items, ct);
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

    /// <summary>
    /// The caves' step: every cave the repository is bound to now, every cave the share was confirmed
    /// for, and every cave the publication of each served file was held to — each existing, the first
    /// two lists the same set, and all publishable. Null state when they pass, with the caves' names.
    /// </summary>
    private async Task<(string? State, IReadOnlyList<string> Names)> CavesAsync(
        PipelineShare share, PipelineProject project, IReadOnlyList<ShareItemJudgement> items, CancellationToken ct)
    {
        var now = await PipelineCaves.UnfilteredAsync(db, project, ct);
        var published = items.Where(i => i.Resolved is not null).Select(i => i.Resolved!.PublicationNumber).Distinct().ToList();
        var publishedCaves = published.Count == 0
            ? []
            : (await db.PipelinePublications.AsNoTracking()
                    .Where(p => p.PipelineProjectId == project.Id && p.Stage == PipelineStageNames.Live && published.Contains(p.Number))
                    .Select(p => p.CoveredCaves)
                    .ToListAsync(ct))
                .SelectMany(c => c)
                .ToList();
        var all = now.Concat(share.CoveredCaves).Concat(publishedCaves).Distinct().ToList();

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

        if (!PipelineShareRules.SameCaves(now, share.CoveredCaves))
        {
            return (PipelineShareStates.ClosedCavesChanged, []);
        }

        var publishable = await FeaturePublication.PublishableCaveIdsAsync(db, protection, all, ct);
        var anyNotPublishable = all.Any(id => !publishable.Contains(id));
        if (!PipelineShareRules.Opens(anyNotPublishable, share.ProtectedAcknowledgedAt is not null))
        {
            return (PipelineShareStates.ClosedProtected, []);
        }

        var names = present.ToDictionary(c => c.Id, c => c.Name ?? string.Empty);
        return (null, [.. now.Select(id => names[id])]);
    }

    /// <summary>Each item, judged: published now, shareable now, and still shown by the cave.</summary>
    private async Task<IReadOnlyList<ShareItemJudgement>> JudgeItemsAsync(
        PipelineProject project, IReadOnlyList<PipelineShareItem> items, CancellationToken ct)
    {
        var live = (await PipelineReleases.LiveAsync(db, project.Id, ct)).ToDictionary(t => t.TargetId, StringComparer.Ordinal);
        var judged = new List<ShareItemJudgement>(items.Count);
        var available = new Dictionary<Guid, bool>();
        foreach (var item in items)
        {
            var (state, resolved) = await ItemStateAsync(project, item, live, available, ct);
            judged.Add(new ShareItemJudgement(item, state, resolved));
        }

        return judged;
    }

    private async Task<(string State, OpenShareItem? Resolved)> ItemStateAsync(
        PipelineProject project,
        PipelineShareItem item,
        IReadOnlyDictionary<string, TargetLive> live,
        Dictionary<Guid, bool> available,
        CancellationToken ct)
    {
        // An item tied to one publication is not something this server makes: it is dropped.
        if (item.PipelinePublicationId is not null)
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        if (!live.TryGetValue(item.TargetId, out var target))
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        // An output the target's Live release no longer has — renamed or removed in the file — is no
        // longer published, whatever an older publication left as a download.
        var inLive = await db.PipelineReleaseOutputs.AsNoTracking()
            .AnyAsync(o => o.PipelineReleaseId == target.ReleaseId && o.TargetId == item.TargetId && o.OutputId == item.OutputId, ct);
        if (!inLive)
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        var published = await PipelineReleases.PublishedFileAsync(db, project.Id, item.TargetId, item.OutputId, ct);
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

        if (!await StillShownAsync(project, item, ct))
        {
            return (PipelineShareItemStates.ChangedByHand, null);
        }

        var publication = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == project.Id && p.Stage == PipelineStageNames.Live && p.Number == publicationNumber)
            .Select(p => new { p.Status, PublishedAt = p.FinishedAt ?? p.CreatedAt })
            .FirstOrDefaultAsync(ct);
        if (publication is not { Status: PipelinePublicationStatus.Applied })
        {
            return (PipelineShareItemStates.NotPublished, null);
        }

        return (PipelineShareItemStates.Resolves, new OpenShareItem(
            item, file, published.Release.Number, publicationNumber, publication.PublishedAt, published));
    }

    /// <summary>
    /// Whether the cave still shows the item's file: an output written into a thing of the cave is
    /// served only while that thing is there, out of the bin, and holds the file the slot last wrote.
    /// An output with no thing of the cave is served as published.
    /// </summary>
    private async Task<bool> StillShownAsync(PipelineProject project, PipelineShareItem item, CancellationToken ct)
    {
        var slot = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == project.Id && s.TargetId == item.TargetId && s.OutputId == item.OutputId && s.RetiredAt == null)
            .OrderByDescending(s => s.UpdatedAt)
            .FirstOrDefaultAsync(ct);
        if (slot is null || slot.Role == PipelineSlotRole.Download)
        {
            return true;
        }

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

        // A sheet is answered through the one reader that withholds a sheet tied to a protected cave.
        return slot.Role != PipelineSlotRole.MapSheet
            || (facts.EntityId is { } mapId && await GeoreferencedMapReads.FindAsync(db, protection, null, mapId, tracked: false, ct) is not null);
    }
}
