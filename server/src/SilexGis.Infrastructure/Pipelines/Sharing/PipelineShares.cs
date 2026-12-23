// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>A refusal of an act on a share, as its route answers it.</summary>
/// <param name="Code">The problem's code.</param>
/// <param name="Status">The status it is answered with.</param>
/// <param name="Index">For a refused item, its place in the request.</param>
/// <param name="State">For a share that cannot be opened, the state that keeps it closed.</param>
public sealed record ShareRefusal(string Code, int Status, int? Index = null, string? State = null);

/// <summary>One published file the share dialog offers: shareable, and published now.</summary>
/// <param name="Path">The file's path in its release, whose last segment is its name.</param>
/// <param name="ReleaseNumber">The release the publication now answering for it took it from.</param>
public sealed record ShareOption(string TargetId, string OutputId, string Path, int ReleaseNumber);

/// <summary>One file a share is asked to list.</summary>
public sealed record ShareItemDraft(string TargetId, string OutputId, string? Label, string? Slug);

/// <summary>What making or changing a share asks for, as the dialog sends it.</summary>
/// <param name="CoveredCaves">The caves the dialog named in its second box: they must be the link's caves now.</param>
public sealed record ShareDraft(
    string Title,
    string? Text,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<ShareItemDraft> Items,
    bool Understood,
    bool Checked,
    IReadOnlyList<Guid> CoveredCaves);

/// <summary>What making or changing a share answers: the share, or the refusal.</summary>
public sealed record ShareResult(PipelineShare? Share, ShareRefusal? Refusal);

/// <summary>What a full administrator was shown of a share when they opened it, or looked at it again.</summary>
/// <param name="UpdatedAt">When the share had last been changed, as the page showed it.</param>
/// <param name="Files">Each item by its slug, with the hash of the file it served then; null for none.</param>
public sealed record ShareSeen(DateTimeOffset UpdatedAt, IReadOnlyDictionary<string, string?> Files);

/// <summary>
/// Making, changing and confirming, withdrawing a linked repository's public share, and what may be
/// said of one — the one place each act's conditions are asked, so a route and the flag a client
/// reads cannot disagree.
/// </summary>
/// <remarks>
/// A share is made closed: a full administrator opens it by a second act, and confirming it again over
/// other caves, or giving it another file, closes it until they open it again. A withdrawal is final.
/// What they looked at is recorded — each file's hash — so that an open share that serves a file
/// published later, or whose words changed, is marked until one of them looks again; neither closes it.
/// The token is shown once at making and afterwards only to somebody who may share now; it is stored
/// as its hash for the public read, and protected for showing again.
/// </remarks>
public sealed class PipelineShares(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    PublisherFitness fitness,
    PipelineShareGate gate,
    IPipelineShareTokenProtector tokens,
    PipelineAudience audience,
    IOptionsMonitor<PipelineOptions> options,
    IConfiguration configuration,
    TimeProvider clock)
{
    /// <summary>What a share's audit rows name as its kind.</summary>
    public const string AuditEntityType = "pipelineShare";

    /// <summary>Where a share's page is, under the installation's address.</summary>
    public const string PagePath = "/p/builds/";

    /// <summary>Whether this server shares build files publicly at all: the pipeline feature and sharing are both on.</summary>
    public bool SwitchedOn => gate.SwitchedOn;

    /// <summary>
    /// Whether <paramref name="ctx"/> may make, change or confirm a share of <paramref name="project"/>
    /// now — null when they may, else the first condition that fails: the switch; what a publisher
    /// is asked short of writing into the caves (an open account that places every cave, reads the
    /// link, and holds Publish on it by a rule); Share on every cave the link covers; no covered cave
    /// protected, in the bin or gone; the link not publishing every build by itself.
    /// </summary>
    public async Task<ShareRefusal?> MayShareAsync(AccessContext ctx, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        if (!gate.SwitchedOn)
        {
            return new ShareRefusal(DataOutCodes.Share.SwitchedOff, 409);
        }

        var verdict = await fitness.CheckWithoutWritingAsync(ctx.UserId, project, ct);
        if (verdict != PublisherVerdict.Fit)
        {
            return new ShareRefusal(
                verdict == PublisherVerdict.NotGivenPublish ? PublishCodes.PublishRightRequired : PublishCodes.PublisherUnfit, 403);
        }

        var caveIds = await PipelineCaves.UnfilteredAsync(db, project, ct);
        var caves = await db.Features.AsNoTracking()
            .Where(f => caveIds.Contains(f.Id) && f.Kind == FeatureKind.Cave)
            .ToListAsync(ct);
        foreach (var cave in caves)
        {
            if (!(await access.DecideAsync(ctx, AccessAction.Share, cave, ct)).Allowed)
            {
                return new ShareRefusal(DataOutCodes.Share.CaveShareRequired, 403);
            }
        }

        var publishable = await FeaturePublication.PublishableCaveIdsAsync(db, protection, caveIds, ct);
        if (caves.Count != caveIds.Count || caveIds.Any(id => !publishable.Contains(id)))
        {
            return new ShareRefusal(DataOutCodes.Share.CaveProtected, 409);
        }

        return project.PublishMode == PipelinePublishMode.EveryBuild
            ? new ShareRefusal(DataOutCodes.Share.AutomaticPublishing, 409)
            : null;
    }

    /// <summary>The caves the link covers now, by id and name, the link's own first — what the dialog's second box names.</summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> CavesNowAsync(PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var ids = await PipelineCaves.UnfilteredAsync(db, project, ct);
        var names = await db.Features.AsNoTracking()
            .Where(f => ids.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.Name ?? string.Empty, ct);
        return [.. ids.Where(names.ContainsKey).Select(id => (id, names[id]))];
    }

    /// <summary>
    /// Makes a share, closed until a full administrator opens it, and tells the people who may open
    /// or manage it. Answers it with its token, this once.
    /// </summary>
    /// <param name="actorName">The maker's name as the notice says it.</param>
    public async Task<(ShareResult Result, string? Token)> MakeAsync(
        AccessContext ctx, PipelineProject project, ShareDraft draft, string actorName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (await CheckAsync(ctx, project, draft, ct) is { } refusal)
        {
            return (new ShareResult(null, refusal), null);
        }

        var now = clock.GetUtcNow();
        var token = PipelineShareRules.NewToken();
        var share = new PipelineShare
        {
            PipelineProjectId = project.Id,
            TokenHash = PipelineShareRules.TokenHash(token),
            TokenProtected = tokens.Protect(token),
            Title = draft.Title.Trim(),
            Text = string.IsNullOrWhiteSpace(draft.Text) ? null : draft.Text.Trim(),
            ExpiresAt = EndOf(draft, now),
            CoveredCaves = [.. draft.CoveredCaves.Distinct()],
            CreatedBy = ctx.UserId,
        };
        db.PipelineShares.Add(share);
        AddItems(share, draft.Items);
        Audit(ctx.UserId, AuditActions.PipelineShareChanged, share, "made", draft, share.ExpiresAt);
        await TellAsync(ctx.UserId, actorName, project, ct);
        await db.SaveChangesAsync(ct);
        return (new ShareResult(share, null), token);
    }

    /// <summary>
    /// Changes a share and confirms it again: the caves the link covers now are written as the caves it
    /// was confirmed for. When they differ from the ones it held, or a file is added, the opening is
    /// cleared — what a full administrator looked at is no longer what is shared — and the people who
    /// may open it are told again. Its address stays.
    /// </summary>
    /// <param name="actorName">The person's name as the notice says it.</param>
    public async Task<ShareResult> ChangeAsync(
        AccessContext ctx, PipelineProject project, PipelineShare share, ShareDraft draft, string actorName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        if (!PipelineShareRules.Live(share.RevokedAt, share.ExpiresAt, share.CreatedAt, options.CurrentValue.EffectivePublicSharingMaxLifetimeDays, now))
        {
            return new ShareResult(null, new ShareRefusal(DataOutCodes.Share.Closed, 409));
        }

        if (await CheckAsync(ctx, project, draft, ct) is { } refusal)
        {
            return new ShareResult(null, refusal);
        }

        var items = await db.PipelineShareItems.Where(i => i.PipelineShareId == share.Id).ToListAsync(ct);
        var had = items.ToDictionary(i => (i.TargetId, i.OutputId));
        var added = draft.Items.Any(i => !had.ContainsKey((i.TargetId, i.OutputId)));
        var caves = draft.CoveredCaves.Distinct().ToArray();
        var closedAgain = added || !PipelineShareRules.SameCaves(caves, share.CoveredCaves);
        if (closedAgain)
        {
            share.OpenedAt = null;
            share.OpenedBy = null;
            share.ChangedSinceOpenedAt = null;
        }

        var title = draft.Title.Trim();
        var text = string.IsNullOrWhiteSpace(draft.Text) ? null : draft.Text.Trim();
        var expiresAt = EndOf(draft, share.CreatedAt);
        var reworded = !string.Equals(title, share.Title, StringComparison.Ordinal)
            || !string.Equals(text, share.Text, StringComparison.Ordinal)
            || expiresAt != share.ExpiresAt;
        share.Title = title;
        share.Text = text;
        share.ExpiresAt = expiresAt;
        share.CoveredCaves = caves;
        db.PipelineShareItems.RemoveRange(items);
        foreach (var item in AddItems(share, draft.Items))
        {
            if (closedAgain || !had.TryGetValue((item.TargetId, item.OutputId), out var was))
            {
                continue;
            }

            reworded |= !string.Equals(was.Slug, item.Slug, StringComparison.Ordinal) || !string.Equals(was.Label, item.Label, StringComparison.Ordinal);

            // What was looked at stays recorded for a file kept, so a change of words does not hide a
            // file published since the look.
            item.OpenedSha256 = was.OpenedSha256;
        }

        // A change of what the page says, after it was opened, is public at once: marked, not closed.
        if (!closedAgain && reworded && share.OpenedAt is not null)
        {
            share.ChangedSinceOpenedAt = now;
        }

        Audit(ctx.UserId, AuditActions.PipelineShareChanged, share, "changed", draft, share.ExpiresAt);
        if (closedAgain)
        {
            await TellAsync(ctx.UserId, actorName, project, ct);
        }

        await db.SaveChangesAsync(ct);
        return new ShareResult(share, null);
    }

    /// <summary>
    /// Opens a share to the public, for a full administrator who has looked at its files, or records
    /// that they looked again at an open share marked as changed since — the files' hashes as they are
    /// now, the mark cleared, the share left open. Refused while the switch is off, for a share that is
    /// over, for one that would stay closed for another reason — so that "opened" is never said of a
    /// share the public still cannot read — and when the share or one of its files is not what the
    /// administrator was shown. An open share with no mark is left as it is.
    /// </summary>
    public async Task<ShareRefusal?> OpenAsync(Guid actorId, PipelineShare share, ShareSeen seen, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(seen);
        if (!SwitchedOn)
        {
            return new ShareRefusal(DataOutCodes.Share.SwitchedOff, 409);
        }

        var judgement = await gate.JudgeAsync(share, ct);
        var state = judgement.State;
        if (state is PipelineShareStates.Withdrawn or PipelineShareStates.Ended)
        {
            return new ShareRefusal(DataOutCodes.Share.Closed, 409);
        }

        if (state is not (PipelineShareStates.Open or PipelineShareStates.WaitingForAdministrator))
        {
            return new ShareRefusal(DataOutCodes.Share.NotOpenable, 409, State: state);
        }

        if (!Saw(share, judgement, seen))
        {
            return new ShareRefusal(DataOutCodes.Share.ChangedSinceSeen, 409);
        }

        var again = state == PipelineShareStates.Open;
        if (again && judgement.PublishedSinceOpenedAt is null && share.ChangedSinceOpenedAt is null)
        {
            return null;
        }

        share.OpenedAt = clock.GetUtcNow();
        share.OpenedBy = actorId;
        share.ChangedSinceOpenedAt = null;
        var served = judgement.Items.ToDictionary(i => i.Item.Id, i => i.Resolved?.File.Sha256);
        foreach (var item in await db.PipelineShareItems.Where(i => i.PipelineShareId == share.Id).ToListAsync(ct))
        {
            item.OpenedSha256 = served.GetValueOrDefault(item.Id);
        }

        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.PipelineShareOpened,
            EntityType = AuditEntityType,
            EntityId = share.Id.ToString(),
            RootEntityType = "pipelineProject",
            RootEntityId = share.PipelineProjectId.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["act"] = again ? "lookedAgain" : "opened",
                ["title"] = share.Title,
                ["coveredCaves"] = share.CoveredCaves,
                ["items"] = judgement.Items.Select(i => i.Item.Slug).ToArray(),
            }),
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Withdraws every share of the installation that is not withdrawn yet, in one audited act. Answers how many.</summary>
    public async Task<int> RevokeAllAsync(Guid actorId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var live = await db.PipelineShares.Where(s => s.RevokedAt == null).ToListAsync(ct);
        foreach (var share in live)
        {
            share.RevokedAt = now;
            share.RevokedBy = actorId;
        }

        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.PipelineSharesRevoked,
            EntityType = AuditEntityType,
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["act"] = "revokedAll",
                ["count"] = live.Count,
                ["shares"] = live.Select(s => s.Id).ToList(),
            }),
        });
        await db.SaveChangesAsync(ct);
        return live.Count;
    }

    /// <summary>
    /// What the share dialog offers: every output of each target's Live release that may be shared
    /// publicly and is published now, as the public read would serve it.
    /// </summary>
    public async Task<IReadOnlyList<ShareOption>> OptionsAsync(PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var offered = new List<ShareOption>();
        foreach (var target in (await PipelineReleases.LiveAsync(db, project.Id, ct)).OrderBy(t => t.TargetId, StringComparer.Ordinal))
        {
            var outputs = await db.PipelineReleaseOutputs.AsNoTracking()
                .Where(o => o.PipelineReleaseId == target.ReleaseId && o.TargetId == target.TargetId)
                .Select(o => o.OutputId)
                .Distinct()
                .ToListAsync(ct);
            foreach (var outputId in outputs.Order(StringComparer.Ordinal))
            {
                var published = await PipelineReleases.PublishedFileAsync(db, project.Id, target.TargetId, outputId, ct);
                if (published is { PublicationNumber: not null } && PublicOutputs.Shareable(published.File.Export, published.File.Path))
                {
                    offered.Add(new ShareOption(target.TargetId, outputId, published.File.Path, published.Release.Number));
                }
            }
        }

        return offered;
    }

    /// <summary>
    /// Whether a live share of the link — neither withdrawn nor ended, while this server shares —
    /// lists the output a thing of the cave is written from: what the thing's page warns of, since
    /// replacing or deleting it there takes it out of the share.
    /// </summary>
    public async Task<bool> SharedPubliclyAsync(Guid projectId, string targetId, string outputId, CancellationToken ct)
    {
        if (!SwitchedOn)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var maxDays = options.CurrentValue.EffectivePublicSharingMaxLifetimeDays;
        var shares = await (
                from share in db.PipelineShares.AsNoTracking()
                where share.PipelineProjectId == projectId && share.RevokedAt == null
                join item in db.PipelineShareItems.AsNoTracking() on share.Id equals item.PipelineShareId
                where item.TargetId == targetId && item.OutputId == outputId
                select new { share.ExpiresAt, share.CreatedAt })
            .ToListAsync(ct);
        return shares.Any(s => PipelineShareRules.Live(null, s.ExpiresAt, s.CreatedAt, maxDays, now));
    }

    /// <summary>Withdraws a share for good; a withdrawn one is left as it is.</summary>
    public async Task WithdrawAsync(Guid actorId, PipelineShare share, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(share);
        if (share.RevokedAt is not null)
        {
            return;
        }

        share.RevokedAt = clock.GetUtcNow();
        share.RevokedBy = actorId;
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.PipelineShareChanged,
            EntityType = AuditEntityType,
            EntityId = share.Id.ToString(),
            RootEntityType = "pipelineProject",
            RootEntityId = share.PipelineProjectId.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?> { ["act"] = "withdrawn", ["title"] = share.Title }),
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The share's page address, when its token can still be read; never stored, never logged.</summary>
    public string? AddressOf(PipelineShare share)
    {
        ArgumentNullException.ThrowIfNull(share);
        return tokens.Unprotect(share.TokenProtected) is { } token ? AddressFor(token) : null;
    }

    /// <summary>The page address of a token.</summary>
    public string AddressFor(string token) => NotificationLinks.SiteUrl(configuration) + PagePath + token;

    /// <summary>How many of the link's shares are live, and how many of those wait for a full administrator.</summary>
    public async Task<(int Live, int Waiting)> CountsAsync(Guid projectId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var maxDays = options.CurrentValue.EffectivePublicSharingMaxLifetimeDays;
        var shares = await db.PipelineShares.AsNoTracking()
            .Where(s => s.PipelineProjectId == projectId && s.RevokedAt == null)
            .Select(s => new { s.ExpiresAt, s.CreatedAt, s.OpenedAt })
            .ToListAsync(ct);
        var live = shares.Where(s => PipelineShareRules.Live(null, s.ExpiresAt, s.CreatedAt, maxDays, now)).ToList();
        return (live.Count, live.Count(s => !PipelineShareRules.Opened(s.OpenedAt)));
    }

    /// <summary>
    /// Tells the people who may open or withdraw a share that one waits: the accounts that hold Manage
    /// on the link and the installation's full administrators, each only if they may be told of the
    /// link's cave and of every cave it covers, never the person who made it. The notice opens the
    /// link's own cave and carries no address of the share.
    /// </summary>
    private async Task TellAsync(Guid actorId, string actorName, PipelineProject project, CancellationToken ct)
    {
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (cave is null)
        {
            return;
        }

        var candidates = new List<Guid>(await audience.ManagersAsync(project, cave, ct));
        if (await FullAdministrators.GroupIdAsync(db, ct) is { } group)
        {
            candidates.AddRange(await FullAdministrators.LiveMemberIds(db, group).ToListAsync(ct));
        }

        var values = new Dictionary<string, string>
        {
            ["actorName"] = actorName,
            ["projectName"] = project.Name,
            ["caveName"] = cave.Name ?? string.Empty,
            ["url"] = $"/caves/{cave.Id}",
        };
        foreach (var recipient in candidates.Distinct().Where(id => id != actorId))
        {
            if (await audience.MayBeToldAsync(recipient, project, cave, ct) is not null)
            {
                PipelineAudience.Enqueue(db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelineShareMade, values, cave.Id);
            }
        }
    }

    /// <summary>The checks making and changing share, in the order a person is told them.</summary>
    private async Task<ShareRefusal?> CheckAsync(AccessContext ctx, PipelineProject project, ShareDraft draft, CancellationToken ct)
    {
        if (await MayShareAsync(ctx, project, ct) is { } refusal)
        {
            return refusal;
        }

        var now = await PipelineCaves.UnfilteredAsync(db, project, ct);
        if (!PipelineShareRules.SameCaves(now, draft.CoveredCaves))
        {
            return new ShareRefusal(DataOutCodes.Share.CavesChanged, 409);
        }

        if (!draft.Understood || !draft.Checked)
        {
            return new ShareRefusal(DataOutCodes.Share.AcknowledgementRequired, 422);
        }

        for (var index = 0; index < draft.Items.Count; index++)
        {
            var item = draft.Items[index];
            var published = await PipelineReleases.PublishedFileAsync(db, project.Id, item.TargetId, item.OutputId, ct);
            if (published is null)
            {
                return new ShareRefusal(DataOutCodes.Share.ItemNotPublished, 422, index);
            }

            if (!PublicOutputs.Shareable(published.File.Export, published.File.Path))
            {
                return new ShareRefusal(DataOutCodes.Share.ItemNotShareable, 422, index);
            }
        }

        var clockNow = clock.GetUtcNow();
        if (draft.ExpiresAt is { } end
            && (end <= clockNow || PipelineShareRules.LatestEnd(options.CurrentValue.EffectivePublicSharingMaxLifetimeDays, clockNow) is { } latest && end > latest))
        {
            return new ShareRefusal(DataOutCodes.Share.ExpiryInvalid, 422);
        }

        return null;
    }

    /// <summary>The end date written: the one asked for, or the longest the installation allows when it sets one.</summary>
    private DateTimeOffset? EndOf(ShareDraft draft, DateTimeOffset from) =>
        draft.ExpiresAt ?? PipelineShareRules.LatestEnd(options.CurrentValue.EffectivePublicSharingMaxLifetimeDays, from);

    private List<PipelineShareItem> AddItems(PipelineShare share, IReadOnlyList<ShareItemDraft> items)
    {
        short position = 0;
        var made = new List<PipelineShareItem>(items.Count);
        foreach (var item in items)
        {
            var row = new PipelineShareItem
            {
                PipelineShareId = share.Id,
                Slug = string.IsNullOrWhiteSpace(item.Slug) ? PipelineShareRules.DefaultSlug(item.TargetId, item.OutputId) : item.Slug,
                Position = position++,
                Label = string.IsNullOrWhiteSpace(item.Label) ? null : item.Label.Trim(),
                TargetId = item.TargetId,
                OutputId = item.OutputId,
            };
            db.PipelineShareItems.Add(row);
            made.Add(row);
        }

        return made;
    }

    /// <summary>
    /// Whether the administrator was shown the share as it is now: its last change, and each item
    /// with the file it serves now — no item more or fewer, and no file other than the one shown.
    /// </summary>
    private static bool Saw(PipelineShare share, ShareJudgement judgement, ShareSeen seen) =>
        share.UpdatedAt == seen.UpdatedAt
        && judgement.Items.Count == seen.Files.Count
        && judgement.Items.All(i => seen.Files.TryGetValue(i.Item.Slug, out var shown)
            && (shown is null
                ? i.Resolved is null
                : PipelineShareRules.SameFile(i.Resolved?.File.Sha256, shown)));

    /// <summary>
    /// One audit row for making, or changing and confirming: who, the title, the end date, the files,
    /// and the two ticks with the caves they were given for. Never the token or its address.
    /// </summary>
    private void Audit(Guid actorId, string action, PipelineShare share, string act, ShareDraft draft, DateTimeOffset? expiresAt) =>
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = action,
            EntityType = AuditEntityType,
            EntityId = share.Id.ToString(),
            RootEntityType = "pipelineProject",
            RootEntityId = share.PipelineProjectId.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["act"] = act,
                ["title"] = share.Title,
                ["expiresAt"] = expiresAt,
                ["items"] = draft.Items.Select(i => $"{i.TargetId}/{i.OutputId}").ToArray(),
                ["understood"] = draft.Understood,
                ["checked"] = draft.Checked,
                ["coveredCaves"] = draft.CoveredCaves.Distinct().ToArray(),
            }),
        });
}
