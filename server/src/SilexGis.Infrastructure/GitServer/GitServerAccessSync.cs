// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>One hosted repository the way an account's own page shows it: the level it would be given, and the branches it may push.</summary>
public sealed record GitRepositoryAccess(string Name, GitCollaboration Level, IReadOnlyList<string> PushableBranches);

/// <summary>
/// The reconciliation's steps about repositories: the inventory of everything on the git server,
/// then for each hosted repository who may read and write it, then who may push each branch its
/// links build — each made as SilexGIS says, whatever is on the server.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything on the server is looked at</b>, not only what SilexGIS made: a repository outside
/// the organisation, one in it that no row names, and a fork are each closed — made private, every
/// collaborator removed — listed, and told to the full administrators once; never deleted.
/// </para>
/// <para>
/// <b>Removals before additions</b>, and a failed addition does not stop a removal: whoever has to
/// lose access loses it in this run, whatever else fails. Lowering a level counts as a removal.
/// </para>
/// <para>
/// <b>The answer is the rule's</b> (<see cref="GitServerAccess.Desired"/>), asked with what each
/// account holds on each link as the API would answer it now, and with every cave the repository
/// has ever held.
/// </para>
/// </remarks>
public sealed class GitServerAccessSync(
    SilexGisDbContext db,
    IGitServer server,
    PipelineLinkRights rights,
    GitAccounts accounts,
    IOptions<GitServerOptions> options,
    TimeProvider clock,
    ILogger<GitServerAccessSync> logger)
{
    private GitServerOptions Settings => options.Value;

    /// <summary>
    /// Step 0: every repository on the server against the rows. What is not SilexGIS's is closed
    /// and listed; a row whose repository is gone is marked missing, and one that is back is taken
    /// up again; every repository's size is written to its row.
    /// </summary>
    /// <returns>Whether every closure succeeded.</returns>
    public async Task<bool> InventoryAsync(
        IReadOnlyList<GitRemoteRepository> repositories, GitServerFindingsBuilder findings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        ArgumentNullException.ThrowIfNull(findings);
        var done = true;
        var rows = await db.GitHostedRepositories.ToListAsync(ct);
        var now = clock.GetUtcNow();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var repository in repositories)
        {
            var row = Ours(repository)
                ? rows.FirstOrDefault(r => string.Equals(r.Name, repository.Name, StringComparison.OrdinalIgnoreCase)
                    && (r.RemoteId is null || r.RemoteId == repository.Id))
                : null;
            if (row is null || repository.Fork)
            {
                try
                {
                    await server.CloseForeignRepositoryAsync(repository, ct);
                }
                catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
                {
                    // Gone since the list was read — a repository a failed request made and undid
                    // meanwhile: nothing to close, and nothing to tell anybody about.
                    continue;
                }
                catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
                {
                    logger.LogWarning("A repository SilexGIS did not make could not be closed ({Failure})", e.Failure);
                    done = false;
                }

                findings.UnownedRepository($"{repository.Owner}/{repository.Name}");
                continue;
            }

            seen.Add(row.Name);
            row.RemoteId ??= repository.Id;
            row.SizeBytes = repository.SizeBytes;
            row.SizeSeenAt = now;
            if (row.State == GitHostedRepositoryState.Missing)
            {
                // Back on the server — a restore of the matching volume: the next step decides
                // whether a link uses it.
                row.State = GitHostedRepositoryState.Active;
            }
        }

        foreach (var row in rows.Where(r => !seen.Contains(r.Name) && r.State != GitHostedRepositoryState.Missing))
        {
            // Nothing is made by itself: the administration page lists it.
            row.State = GitHostedRepositoryState.Missing;
        }

        await db.SaveChangesAsync(ct);
        await TellUnownedAsync(findings, ct);
        return done;
    }

    /// <summary>
    /// Steps 2 and 3: for each hosted repository, its set of caves completed, its collaborators made
    /// what the rule says, and the rule of each branch its links build.
    /// </summary>
    /// <param name="users">Every account on the server, read in this run.</param>
    /// <returns>Whether every removal it had to make succeeded.</returns>
    public async Task<bool> RepositoriesAsync(
        IReadOnlyList<GitRemoteUser> users, GitServerFindingsBuilder findings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(findings);
        var removalsDone = true;
        var service = users.FirstOrDefault(u => GitServerBootstrap.IsService(u, Settings))?.Id;
        var rows = await db.GitHostedRepositories
            .Where(r => r.State != GitHostedRepositoryState.Missing)
            .OrderBy(r => r.Name)
            .ToListAsync(ct);
        var accountRows = await db.GitAccounts.AsNoTracking().Where(a => a.RemoteId != null).ToListAsync(ct);
        foreach (var row in rows)
        {
            try
            {
                removalsDone &= await RepositoryAsync(row, accountRows, service, findings, ct);
            }
            catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
            {
                logger.LogWarning("A hosted repository could not be reconciled ({Failure})", e.Failure);
                removalsDone = false;
            }
        }

        await db.SaveChangesAsync(ct);
        return removalsDone;
    }

    /// <summary>
    /// The hosted repositories the account <paramref name="userId"/> would be let read, as the
    /// reconciliation would decide it now — for the person's own page.
    /// </summary>
    public async Task<IReadOnlyList<GitRepositoryAccess>> ForAccountAsync(Guid userId, CancellationToken ct)
    {
        var row = await db.GitAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId && a.RemoteId != null, ct);
        if (row is null)
        {
            return [];
        }

        var answer = new List<GitRepositoryAccess>();
        var names = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.HostedRepository != null)
            .Select(p => p.HostedRepository!)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(ct);
        foreach (var name in names)
        {
            var links = await LinksOfAsync(name, ct);
            var desired = await DesiredAsync(name, links, [row], ct);
            var level = desired.Levels.GetValueOrDefault(row.RemoteId!.Value);
            if (level == GitCollaboration.None)
            {
                continue;
            }

            answer.Add(new GitRepositoryAccess(
                name,
                level,
                [.. desired.PushLists.Where(p => p.Value.Contains(row.RemoteId!.Value)).Select(p => p.Key).Order(StringComparer.Ordinal)]));
        }

        return answer;
    }

    /// <summary>What the rule gives each of <paramref name="accountRows"/> on the repository built by <paramref name="links"/>.</summary>
    public async Task<GitDesiredAccess> DesiredAsync(
        string name, IReadOnlyList<PipelineProject> links, IReadOnlyList<GitAccount> accountRows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(accountRows);
        var caves = await HostedRepositoryCaves.OfAsync(db, name, ct);
        var candidates = new List<GitAccessCandidate>(accountRows.Count);
        foreach (var account in accountRows.Where(a => a.RemoteId is not null))
        {
            var standing = await accounts.StandingAsync(account.UserId, ct);
            var held = new Dictionary<Guid, GitLinkStanding>();
            var places = false;
            if (account.State == GitAccountState.Active && standing != GitAccountStanding.Closed && links.Count > 0)
            {
                var ctx = await AccessContextResolver.ResolveAsync(db, account.UserId, ct);
                places = await rights.PlacesAllAsync(ctx, caves, ct);
                if (places)
                {
                    foreach (var link in links)
                    {
                        held[link.Id] = await rights.OfAsync(ctx, link, ct);
                    }
                }
            }

            candidates.Add(new GitAccessCandidate(account.RemoteId!.Value, account.State, standing, places, held));
        }

        return GitServerAccess.Desired(
            [.. links.Select(l => new GitAccessLink(l.Id, l.Branch, l.ProtectBranch))], candidates);
    }

    private async Task<bool> RepositoryAsync(
        GitHostedRepository row, IReadOnlyList<GitAccount> accountRows, long? service, GitServerFindingsBuilder findings, CancellationToken ct)
    {
        var links = await LinksOfAsync(row.Name, ct);
        foreach (var link in links)
        {
            await HostedRepositoryCaves.RecordAsync(db, link, clock, ct);
        }

        var removalsDone = true;
        if (links.Count > 0 && row.State == GitHostedRepositoryState.Archived)
        {
            // A link uses it again: an archived repository takes no collaborator and no push. One
            // the server will not unarchive now still has its removals made below, in this run.
            if (await TryAsync(() => server.SetArchivedAsync(row.Name, false, ct), "unarchive a repository a link uses again"))
            {
                row.State = GitHostedRepositoryState.Active;
                row.ArchivedAt = null;
            }
            else
            {
                removalsDone = false;
            }
        }

        var desired = await DesiredAsync(row.Name, links, accountRows, ct);
        var current = await server.ListCollaboratorsAsync(row.Name, ct);

        // Removals first — and lowered levels with them — then additions and raised levels. A
        // collaborator no row names is removed, as is any level of administration somebody gave by hand.
        foreach (var (account, level) in current.Where(c => c.Key != service).OrderBy(c => c.Key))
        {
            var wanted = desired.Levels.GetValueOrDefault(account);
            if (wanted == GitCollaboration.None || level == GitCollaboration.Admin || level > wanted)
            {
                removalsDone &= await TryAsync(
                    () => wanted == GitCollaboration.None
                        ? server.RemoveCollaboratorAsync(row.Name, account, ct)
                        : server.SetCollaboratorAsync(row.Name, account, wanted, ct),
                    "remove or lower a collaborator");
            }
        }

        foreach (var (account, wanted) in desired.Levels.Where(l => l.Value != GitCollaboration.None).OrderBy(l => l.Key))
        {
            if (current.GetValueOrDefault(account) is var level && level < wanted)
            {
                await TryAsync(() => server.SetCollaboratorAsync(row.Name, account, wanted, ct), "add or raise a collaborator");
            }
        }

        findings.Collaborators(row.Name, desired.Levels.Count(l => l.Value != GitCollaboration.None));
        if (links.Count == 0)
        {
            // No link uses it: nobody collaborates on it, and it is archived until an administrator deletes it.
            if (row.State == GitHostedRepositoryState.Active)
            {
                await server.SetArchivedAsync(row.Name, true, ct);
                row.State = GitHostedRepositoryState.Archived;
                row.ArchivedAt ??= clock.GetUtcNow();
            }

            return removalsDone;
        }

        foreach (var (branch, wanted) in desired.PushLists.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var (protectedNow, pushers) = await ProtectAsync(row.Name, branch, wanted, ct);
            removalsDone &= protectedNow;
            findings.PushList(row.Name, branch, pushers);
        }

        return removalsDone;
    }

    /// <summary>
    /// Step 3 for one branch: the rule exists, pushes only by its list, and its list is the rule's —
    /// entries removed before entries added. A rule somebody changed by hand is put back.
    /// </summary>
    /// <returns>
    /// Whether the rule, as the server holds it after the last call, protects the branch — it exists,
    /// restricts pushes, lists the service account and nobody the rule does not let push — and how
    /// many people besides SilexGIS it lets push. The server silently leaves off the list anybody
    /// without write access at that moment, so the count is read back, never assumed. A branch
    /// without its rule can be pushed, forced and deleted by every writer of the repository: that is
    /// a removal not done, and the run is not complete.
    /// </returns>
    private async Task<(bool Protected, int Pushers)> ProtectAsync(string name, string branch, IReadOnlyList<long> wanted, CancellationToken ct)
    {
        var rule = await server.BranchRuleAsync(name, branch, ct);
        if (Holds(rule, wanted) && rule!.Pushers.Order().SequenceEqual(wanted.Order()))
        {
            return (true, rule.Pushers.Count);
        }

        if (rule is not null && (rule.Pushers.Except(wanted).Any() || rule.UnknownPushers.Count > 0 || !rule.PushRestricted))
        {
            await TryAsync(
                () => server.SetBranchRuleAsync(name, branch, [.. rule.Pushers.Intersect(wanted)], ct), "take people off a push list");
        }

        await TryAsync(() => server.SetBranchRuleAsync(name, branch, wanted, ct), "set a push list");
        var after = await server.BranchRuleAsync(name, branch, ct);
        if (!Holds(after, wanted))
        {
            logger.LogWarning("A branch a hosted link builds is not protected as it should be after the run; the next run tries again");
            return (false, after?.Pushers.Count ?? 0);
        }

        return (true, after!.Pushers.Count);
    }

    // A rule that protects the branch: it restricts pushes, SilexGIS may push, and nobody may whom
    // the rule does not name. Fewer pushers than wanted is not a breach: nobody can push who should not.
    private static bool Holds(GitBranchRule? rule, IReadOnlyList<long> wanted) =>
        rule is { PushRestricted: true, ServiceAccountListed: true, UnknownPushers.Count: 0 }
        && rule.Pushers.All(wanted.Contains);

    private Task<List<PipelineProject>> LinksOfAsync(string name, CancellationToken ct) =>
        db.PipelineProjects.AsNoTracking().Where(p => p.HostedRepository == name).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);

    private bool Ours(GitRemoteRepository repository) =>
        string.Equals(repository.Owner, Settings.Organization, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> TryAsync(Func<Task> act, string what)
    {
        try
        {
            await act();
            return true;
        }
        catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
        {
            logger.LogWarning("The reconciliation could not {What} ({Failure})", what, e.Failure);
            return false;
        }
    }

    /// <summary>
    /// Tells the full administrators about repositories SilexGIS did not make that no earlier run
    /// told them of — once per repository; a repository that goes and comes back is told again.
    /// </summary>
    private async Task TellUnownedAsync(GitServerFindingsBuilder findings, CancellationToken ct)
    {
        var state = await GitServerSql.StateAsync(db, ct);
        var before = GitServerFindings.Read(state.Findings);
        var unowned = findings.Unowned;
        var told = before.UnownedTold ?? [];
        var fresh = unowned.Where(n => !told.Contains(n, StringComparer.Ordinal)).ToList();
        findings.Told([.. unowned]);
        if (fresh.Count == 0)
        {
            return;
        }

        foreach (var administrator in await FullAdministrators.LiveMemberIdsAsync(db, ct))
        {
            NotificationQueue.Enqueue(
                db,
                administrator,
                NotificationCategory.SecurityAlerts,
                MessageTemplateCatalog.NotifyGitServerUnowned,
                new Dictionary<string, string>
                {
                    ["count"] = fresh.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        // Written with the notices, so that a run that fails after this point does not tell again.
        state.Findings = (before with { UnownedTold = [.. told.Union(fresh, StringComparer.Ordinal)] }).Write();
        await db.SaveChangesAsync(ct);
    }
}
