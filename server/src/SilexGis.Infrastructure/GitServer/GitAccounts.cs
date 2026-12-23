// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>How a request about a git account ended: done, or refused with a stable code.</summary>
public sealed record GitAccountOutcome(GitAccount? Account, string? Problem)
{
    public static GitAccountOutcome Refused(string code) => new(null, code);
}

/// <summary>
/// People's accounts on the installation's git server: made when a person asks, closed when they
/// give it up or their SilexGIS account closes, and kept in step with their SilexGIS account by the
/// reconciliation.
/// </summary>
/// <remarks>
/// <para>
/// <b>Row first.</b> The row is written <see cref="GitAccountState.Pending"/> before the account is
/// made, so that a failure between the two leaves a row the reconciliation finishes or removes, and
/// never an account nothing names.
/// </para>
/// <para>
/// <b>Nothing of the person but the chosen name.</b> The address is the name at the installation's
/// no-reply domain — the person's sign-in address is not copied into a second system — and no full
/// name is set: the people who collaborate on a repository can list each other. The password is
/// random, kept nowhere and never set again: nobody signs in to the git server's pages, and with a
/// password a person could make tokens SilexGIS never hears of.
/// </para>
/// <para>
/// <b>Known by number.</b> Every account is matched by the server's number for it, never by name: a
/// name found changed is changed back, and a name nobody holds any more cannot pass for its old
/// holder.
/// </para>
/// </remarks>
public sealed class GitAccounts(
    SilexGisDbContext db,
    IGitServer server,
    GitTokens tokens,
    GitServerSyncQueue sync,
    IOptions<GitServerOptions> options,
    TimeProvider clock,
    ILogger<GitAccounts> logger)
{
    /// <summary>A pending row older than this is finished or removed by the reconciliation.</summary>
    public static readonly TimeSpan PendingGrace = TimeSpan.FromMinutes(1);

    private GitServerOptions Settings => options.Value;

    /// <summary>The names the installation's own service account and organisation hold, which nobody else may take.</summary>
    public IReadOnlyList<string> OwnNames => [Settings.ServiceUser, Settings.Organization];

    /// <summary>The address SilexGIS gives an account it makes: the name at the no-reply domain.</summary>
    public string AddressOf(string username) => $"{username}@{Settings.NoReplyDomain}";

    /// <summary>Whether an account on the server carries SilexGIS's own address domain — the mark of one SilexGIS made.</summary>
    public bool CarriesOwnDomain(GitRemoteUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Email.EndsWith("@" + Settings.NoReplyDomain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where a SilexGIS account stands for the git server now: open, suspended for a while, or closed.</summary>
    /// <summary>The name offered to a person who has no git account yet, made from their display name.</summary>
    public async Task<string> ProposedUsernameAsync(Guid userId, CancellationToken ct)
    {
        var displayName = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        return GitAccountRules.ProposeUsername(displayName, OwnNames) ?? string.Empty;
    }

    public async Task<GitAccountStanding> StandingAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var account = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.LockoutEnd })
            .FirstOrDefaultAsync(ct);
        return GitAccountStandingRules.Of(account is not null, account?.LockoutEnd, now);
    }

    /// <summary>
    /// Makes the person an account on the git server under <paramref name="username"/>. Refused with
    /// <c>git_account.exists</c>, <c>git_account.name_invalid</c>, <c>git_account.name_taken</c> or
    /// <c>git_server.unreachable</c> — the last leaving the row pending for the reconciliation.
    /// </summary>
    public async Task<GitAccountOutcome> CreateAsync(Guid userId, string username, CancellationToken ct)
    {
        if (await db.GitAccounts.AnyAsync(a => a.UserId == userId, ct))
        {
            return GitAccountOutcome.Refused(GitAccessCodes.AccountExists);
        }

        if (!GitAccountRules.UsernameValid(username, OwnNames))
        {
            return GitAccountOutcome.Refused(GitAccessCodes.AccountNameInvalid);
        }

        if (await db.GitAccounts.AnyAsync(a => a.Username == username, ct))
        {
            return GitAccountOutcome.Refused(GitAccessCodes.AccountNameTaken);
        }

        var row = new GitAccount { UserId = userId, Username = username, State = GitAccountState.Pending };
        db.GitAccounts.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            db.ChangeTracker.Clear();
            return GitAccountOutcome.Refused(
                unique.ConstraintName == "ux_git_accounts_username" ? GitAccessCodes.AccountNameTaken : GitAccessCodes.AccountExists);
        }

        // The server's cooldown on freed names does not hold back an administrator, which the service
        // account is: a name freed by a closure can be taken again at once. Accepted, because nothing
        // rests on it — an account made here has a password nobody knows, and its tokens and its
        // collaborations go when it closes, so whoever takes the name next inherits nothing.
        GitRemoteUser made;
        try
        {
            made = await server.CreateUserAsync(username, AddressOf(username), RandomPassword(), ct);
        }
        catch (GitServerException e) when (e.Failure is GitServerFailure.Conflict or GitServerFailure.Refused)
        {
            // Taken there, or a name the server keeps for itself: nothing was made, so the row goes.
            db.GitAccounts.Remove(row);
            await db.SaveChangesAsync(ct);
            return GitAccountOutcome.Refused(
                e.Failure == GitServerFailure.Conflict ? GitAccessCodes.AccountNameTaken : GitAccessCodes.AccountNameInvalid);
        }
        catch (GitServerException)
        {
            // Whether the account was made is not known: the row stays pending, and the
            // reconciliation finishes it or removes it with whatever account carries its name.
            return GitAccountOutcome.Refused(GitAccessCodes.ServerUnreachable);
        }

        row.RemoteId = made.Id;
        row.State = GitAccountState.Active;
        row.SyncedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await sync.NowAsync(ct);
        return new GitAccountOutcome(row, null);
    }

    /// <summary>
    /// The person gives their git account up: every token revoked, the row closing, and the account
    /// removed from the git server — now when the server answers, else by the reconciliation.
    /// </summary>
    public async Task<GitAccountOutcome> CloseAsync(Guid userId, CancellationToken ct)
    {
        var row = await db.GitAccounts.FirstOrDefaultAsync(a => a.UserId == userId, ct);
        if (row is null)
        {
            return GitAccountOutcome.Refused(GitAccessCodes.AccountNotFound);
        }

        await tokens.MarkAllRevokedAsync(userId, ct);
        row.State = GitAccountState.Closing;
        await db.SaveChangesAsync(ct);

        try
        {
            var users = await server.ListUsersAsync(ct);
            await FinishClosingAsync(row, users, ct);
        }
        catch (GitServerException e)
        {
            logger.LogInformation("A git account could not be removed from the git server yet ({Failure}); the reconciliation will", e.Failure);
        }

        await sync.NowAsync(ct);
        return new GitAccountOutcome(row, null);
    }

    /// <summary>
    /// The accounts step of the reconciliation: the server's accounts against the rows, matched by
    /// number. Names put back; sign-in forbidden while a SilexGIS account is suspended and allowed
    /// again after; a closed one's tokens deleted; closing rows finished; pending rows finished or
    /// removed; tokens no live row names deleted; and accounts no row names removed when they are
    /// SilexGIS's own leftovers, otherwise shut out and listed — never deleted.
    /// </summary>
    /// <param name="users">Every account on the server, read in this run.</param>
    /// <param name="owners">The owners of every repository on the server, read in this run.</param>
    /// <returns>Whether every removal it had to make succeeded.</returns>
    public async Task<bool> ReconcileAsync(
        IReadOnlyList<GitRemoteUser> users, IReadOnlySet<string> owners, GitServerFindingsBuilder findings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(findings);
        var now = clock.GetUtcNow();
        var removalsDone = true;
        var rows = await db.GitAccounts.OrderBy(a => a.CreatedAt).ToListAsync(ct);
        var byNumber = users.ToDictionary(u => u.Id);
        var claimed = new HashSet<long>();

        foreach (var row in rows)
        {
            try
            {
                switch (row.State)
                {
                    case GitAccountState.Pending:
                        await SettlePendingAsync(row, users, rows, now, claimed, ct);
                        break;
                    case GitAccountState.Closing:
                        if (row.RemoteId is { } closing)
                        {
                            claimed.Add(closing);
                        }

                        removalsDone &= await FinishClosingAsync(row, users, ct);
                        break;
                    default:
                        removalsDone &= await KeepActiveAsync(row, byNumber, claimed, findings, now, ct);
                        break;
                }
            }
            catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
            {
                // One account's failure does not stop another's removal; the run says it fell short.
                logger.LogWarning("A git account could not be reconciled ({Failure})", e.Failure);
                removalsDone = false;
            }
        }

        await db.SaveChangesAsync(ct);

        // An account being made this minute is not a leftover: its row has not been confirmed yet.
        var young = rows.Where(r => r.State == GitAccountState.Pending && now - r.CreatedAt < PendingGrace)
            .Select(r => r.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var user in users)
        {
            if (claimed.Contains(user.Id) || GitServerBootstrap.IsService(user, Settings) || young.Contains(user.Username))
            {
                continue;
            }

            try
            {
                if (CarriesOwnDomain(user) && !owners.Contains(user.Username))
                {
                    // A leftover of SilexGIS's own: an account whose row went with its person. Its
                    // sign-in is forbidden first, so a deletion the server refuses still shuts it out,
                    // its tokens with it, until a later run deletes it.
                    if (user.SignInAllowed)
                    {
                        await server.SetSignInAllowedAsync(user.Id, false, ct);
                    }

                    await server.DeleteUserAsync(user.Id, ct);
                    continue;
                }

                if (user.SignInAllowed)
                {
                    await server.SetSignInAllowedAsync(user.Id, false, ct);
                }

                findings.UnknownAccount(user.Username);
            }
            catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
            {
                logger.LogWarning("An account SilexGIS did not make could not be shut out ({Failure})", e.Failure);
                findings.UnknownAccount(user.Username);
                removalsDone = false;
            }
        }

        return removalsDone;
    }

    private async Task<bool> KeepActiveAsync(
        GitAccount row,
        IReadOnlyDictionary<long, GitRemoteUser> byNumber,
        HashSet<long> claimed,
        GitServerFindingsBuilder findings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (row.RemoteId is not { } number || !byNumber.TryGetValue(number, out var user))
        {
            // The account is gone from the server — removed by hand, or a restore of another
            // moment. The row goes with its tokens, and the person may ask for one again.
            db.GitAccounts.Remove(row);
            return true;
        }

        claimed.Add(number);
        if (!string.Equals(user.Username, row.Username, StringComparison.Ordinal))
        {
            await server.RenameUserAsync(number, row.Username, ct);
            findings.RenamedBack();
        }

        var standing = await StandingAsync(row.UserId, ct);
        var removalsDone = true;
        switch (standing)
        {
            case GitAccountStanding.Open:
                if (!user.SignInAllowed)
                {
                    await server.SetSignInAllowedAsync(number, true, ct);
                }

                removalsDone = await tokens.ReconcileAccountAsync(row, findings, ct);
                break;
            case GitAccountStanding.Suspended:
                // Sign-in forbidden cuts every token at once; nothing is deleted, so the same
                // tokens work again when the lock ends by itself.
                if (user.SignInAllowed)
                {
                    await server.SetSignInAllowedAsync(number, false, ct);
                }

                removalsDone = await tokens.ReconcileAccountAsync(row, findings, ct);
                break;
            default:
                if (user.SignInAllowed)
                {
                    await server.SetSignInAllowedAsync(number, false, ct);
                }

                await tokens.MarkAllRevokedAsync(row.UserId, ct);
                removalsDone = await tokens.DeleteEveryTokenAsync(row, findings, countUnnamed: true, ct);
                break;
        }

        row.SyncedAt = now;
        return removalsDone;
    }

    private async Task SettlePendingAsync(
        GitAccount row, IReadOnlyList<GitRemoteUser> users, IReadOnlyList<GitAccount> rows, DateTimeOffset now,
        HashSet<long> claimed, CancellationToken ct)
    {
        if (now - row.CreatedAt < PendingGrace)
        {
            return;
        }

        var taken = rows.Where(r => r.RemoteId is not null).Select(r => r.RemoteId!.Value).ToHashSet();
        var made = users.FirstOrDefault(u =>
            string.Equals(u.Username, row.Username, StringComparison.OrdinalIgnoreCase)
            && CarriesOwnDomain(u)
            && !taken.Contains(u.Id));
        if (made is not null && await StandingAsync(row.UserId, ct) != GitAccountStanding.Closed)
        {
            row.RemoteId = made.Id;
            row.State = GitAccountState.Active;
            row.SyncedAt = now;
            claimed.Add(made.Id);
            return;
        }

        // Nothing was made, or the person has gone meanwhile: the row goes, and an account carrying
        // its name and SilexGIS's domain is a leftover the unknown-accounts pass removes.
        db.GitAccounts.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A closing row: sign-in forbidden, every token deleted, the account removed there, then the row.</summary>
    private async Task<bool> FinishClosingAsync(GitAccount row, IReadOnlyList<GitRemoteUser> users, CancellationToken ct)
    {
        var user = row.RemoteId is { } number ? users.FirstOrDefault(u => u.Id == number) : null;
        if (user is not null)
        {
            if (user.SignInAllowed)
            {
                await server.SetSignInAllowedAsync(user.Id, false, ct);
            }

            await tokens.DeleteEveryTokenAsync(row, findings: null, countUnnamed: false, ct);
            try
            {
                await server.DeleteUserAsync(user.Id, ct);
            }
            catch (GitServerException e) when (e.Failure == GitServerFailure.Refused)
            {
                // It owns a repository somebody made it: shut out, kept, and tried again.
                logger.LogWarning("A closing git account owns a repository and could not be removed; it stays shut out");
                return false;
            }
        }

        db.GitAccounts.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Long, random, and kept nowhere: nobody, the person included, ever knows it.
    private static string RandomPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}

/// <summary>What one reconciliation found, gathered as it goes and written once at its end.</summary>
public sealed class GitServerFindingsBuilder
{
    private readonly SortedSet<string> unknownAccounts = new(StringComparer.Ordinal);
    private readonly SortedSet<string> unownedRepositories = new(StringComparer.Ordinal);
    private readonly SortedSet<string> told = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> collaborators = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> pushLists = new(StringComparer.Ordinal);
    private int tokensRemoved;
    private int renamedBack;

    public void UnknownAccount(string name) => unknownAccounts.Add(name);

    public void UnownedRepository(string ownerAndName) => unownedRepositories.Add(ownerAndName);

    /// <summary>The repositories SilexGIS did not make that this run found, as owner/name.</summary>
    public IReadOnlyCollection<string> Unowned => unownedRepositories;

    /// <summary>The unowned repositories the full administrators have now been told of.</summary>
    public void Told(IEnumerable<string> ownerAndNames) => told.UnionWith(ownerAndNames);

    public void Collaborators(string repository, int count) => collaborators[repository] = count;

    public void PushList(string repository, string branch, int count) => pushLists[GitServerFindings.PushListKey(repository, branch)] = count;

    public void TokenRemovedWithoutRow() => tokensRemoved++;

    public void RenamedBack() => renamedBack++;

    public GitServerFindings Build() =>
        new([.. unknownAccounts], [.. unownedRepositories], tokensRemoved, renamedBack, [.. told], new Dictionary<string, int>(collaborators), new Dictionary<string, int>(pushLists));
}
