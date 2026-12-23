// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>How a request for a token ended: the row and the secret, once, or a stable code.</summary>
public sealed record GitTokenOutcome(GitToken? Token, string? Secret, string? Problem)
{
    public static GitTokenOutcome Refused(string code) => new(null, null, code);
}

/// <summary>
/// People's git tokens: made by the git server on SilexGIS's request and shown once, revoked by
/// their holder or by an administrator, ended by SilexGIS's own date — and every token on the
/// server is one SilexGIS has a live row for.
/// </summary>
/// <remarks>
/// <para>
/// <b>Row first.</b> The row is written with no token id, then the token is made under the name
/// <c>silexgis-&lt;row id&gt;</c>, then the row takes the token's id. A failure between the two
/// leaves a row to clean up and never a live secret nothing names; a pending row older than a
/// minute is removed, with whatever token carries its name.
/// </para>
/// <para>
/// <b>Every token there, against the rows.</b> The sweep, and the reconciliation's accounts step,
/// list each account's tokens on the server and delete every one no confirmed, unrevoked,
/// unexpired row names — one restored with an older volume, one left by a failed request, one
/// made any way SilexGIS does not know.
/// </para>
/// <para>
/// The secret passes through the one answer that makes it and is stored nowhere: SilexGIS never
/// checks a git token, the git server does.
/// </para>
/// </remarks>
public sealed class GitTokens(
    SilexGisDbContext db,
    IGitServer server,
    IOptions<GitServerOptions> options,
    TimeProvider clock,
    ILogger<GitTokens> logger)
{
    private GitServerOptions Settings => options.Value;

    /// <summary>The lifetimes a new token may have on this installation, and the one it gets when none is named.</summary>
    public (IReadOnlyList<int> Offered, int Default) Lifetimes =>
        (GitTokenRules.Offered(Settings.TokenMaxDays), GitTokenRules.ResolveDays(null, Settings.TokenDefaultDays, Settings.TokenMaxDays)!.Value);

    /// <summary>The person's tokens that are made, not revoked and not ended, newest first.</summary>
    public async Task<IReadOnlyList<GitToken>> LiveAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.GitTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RemoteId != null && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Makes a token for the person's git account. Refused with <c>git_account.not_found</c>,
    /// <c>git_token.lifetime_invalid</c>, <c>git_token.limit</c>, <c>git_token.name_taken</c> or
    /// <c>git_server.unreachable</c>; the secret is in the answer and nowhere else.
    /// </summary>
    public async Task<GitTokenOutcome> CreateAsync(
        Guid userId, string name, GitTokenAccess access, int? expiresInDays, CancellationToken ct)
    {
        var account = await db.GitAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.UserId == userId && a.State == GitAccountState.Active && a.RemoteId != null, ct);
        if (account is null)
        {
            return GitTokenOutcome.Refused(GitAccessCodes.AccountNotFound);
        }

        if (GitTokenRules.ResolveDays(expiresInDays, Settings.TokenDefaultDays, Settings.TokenMaxDays) is not { } days)
        {
            return GitTokenOutcome.Refused(GitAccessCodes.TokenLifetimeInvalid);
        }

        var now = clock.GetUtcNow();
        await RetireAsync(userId, now, ct);
        var held = await db.GitTokens.CountAsync(t => t.UserId == userId && t.RevokedAt == null, ct);
        if (!GitTokenRules.UnderCap(held, Settings.MaxTokensPerAccount))
        {
            return GitTokenOutcome.Refused(GitAccessCodes.TokenLimit);
        }

        var label = name.Trim();
        if (await db.GitTokens.AnyAsync(t => t.UserId == userId && t.RevokedAt == null && t.Name == label, ct))
        {
            return GitTokenOutcome.Refused(GitAccessCodes.TokenNameTaken);
        }

        var row = new GitToken
        {
            UserId = userId,
            Name = label,
            Access = access,
            CreatedAt = now,
            ExpiresAt = now.AddDays(days),
        };
        db.GitTokens.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return GitTokenOutcome.Refused(GitAccessCodes.TokenNameTaken);
        }

        GitRemoteToken made;
        try
        {
            made = await server.CreateTokenAsync(account.RemoteId!.Value, GitTokenRules.RemoteName(row.Id), access, ct);
        }
        catch (GitServerException e)
        {
            // Whether it was made is not known: the row stays pending, and the sweep removes it a
            // minute on, deleting whatever token carries its name. The person was shown no secret,
            // and will try again with the same label: the row gives the label up at once — the token
            // on the server is named after the row's id, never after its label.
            logger.LogWarning("A git token could not be made ({Failure}); its row is left for the sweep", e.Failure);
            row.Name = UnmadeLabel(row.Id);
            await db.SaveChangesAsync(CancellationToken.None);
            return GitTokenOutcome.Refused(GitAccessCodes.ServerUnreachable);
        }

        row.RemoteId = made.Id;
        row.LastEight = made.LastEight.Length == 8 ? made.LastEight : made.Secret?[^8..];
        Notify(userId, MessageTemplateCatalog.NotifyGitTokenCreated, row.Name);
        await db.SaveChangesAsync(ct);
        return new GitTokenOutcome(row, made.Secret, null);
    }

    /// <summary>
    /// Revokes one of the person's tokens: marked first, then deleted on the server; a failure there
    /// leaves the mark and the sweep tries again. Another person's token is not found.
    /// </summary>
    public async Task<string?> RevokeAsync(Guid userId, Guid tokenId, CancellationToken ct)
    {
        var row = await db.GitTokens.FirstOrDefaultAsync(t => t.Id == tokenId && t.UserId == userId, ct);
        if (row is null)
        {
            return GitAccessCodes.TokenNotFound;
        }

        if (row.RevokedAt is not null)
        {
            return null;
        }

        row.RevokedAt = clock.GetUtcNow();
        Notify(userId, MessageTemplateCatalog.NotifyGitTokenRevoked, row.Name);
        await db.SaveChangesAsync(ct);

        var account = await db.GitAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId, ct);
        if (account?.RemoteId is { } number && row.RemoteId is { } remote)
        {
            try
            {
                await server.DeleteTokenAsync(number, remote, ct);
            }
            catch (GitServerException e) when (e.Failure != GitServerFailure.NotFound)
            {
                logger.LogWarning("A revoked git token could not be deleted on the git server yet ({Failure}); the sweep will", e.Failure);
            }
        }

        return null;
    }

    /// <summary>
    /// An administrator's act: every token of the person revoked, and every token their account has
    /// on the server deleted, whatever names it; the person is told. Refused with
    /// <c>git_account.not_found</c> for a person with no git account.
    /// </summary>
    public async Task<string?> RevokeAllAsync(Guid userId, CancellationToken ct)
    {
        var account = await db.GitAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId, ct);
        if (account is null)
        {
            return GitAccessCodes.AccountNotFound;
        }

        var revoked = await MarkAllRevokedAsync(userId, ct);
        foreach (var name in revoked)
        {
            Notify(userId, MessageTemplateCatalog.NotifyGitTokenRevoked, name);
        }

        await db.SaveChangesAsync(ct);
        try
        {
            await DeleteEveryTokenAsync(account, findings: null, countUnnamed: false, ct);
        }
        catch (GitServerException e)
        {
            // Every row is marked, so the next sweep deletes whatever is still there.
            logger.LogWarning("A person's git tokens could not all be deleted on the git server yet ({Failure}); the sweep will", e.Failure);
        }

        return null;
    }

    /// <summary>Marks every token of the person revoked that is not yet; answers their labels.</summary>
    public async Task<IReadOnlyList<string>> MarkAllRevokedAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var live = await db.GitTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var row in live)
        {
            row.RevokedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return [.. live.Where(t => t.RemoteId is not null).Select(t => t.Name)];
    }

    /// <summary>Deletes every token the account has on the server, whatever names it.</summary>
    /// <returns>Whether every deletion succeeded.</returns>
    public async Task<bool> DeleteEveryTokenAsync(GitAccount account, GitServerFindingsBuilder? findings, bool countUnnamed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.RemoteId is not { } number)
        {
            return true;
        }

        var rows = await db.GitTokens.AsNoTracking().Where(t => t.UserId == account.UserId).Select(t => t.Id).ToListAsync(ct);
        var done = true;
        foreach (var token in await server.ListTokensAsync(number, ct))
        {
            done &= await DeleteAsync(number, token, ct);
            if (countUnnamed && findings is not null && (GitTokenRules.RowOf(token.Name) is not { } id || !rows.Contains(id)))
            {
                findings.TokenRemovedWithoutRow();
            }
        }

        return done;
    }

    /// <summary>
    /// One account's tokens on the server against its rows: deletes there every token whose date has
    /// come, whose row is revoked, or that no confirmed row names — except one whose pending row is
    /// younger than a minute, which is being made. Those no row named at all are counted.
    /// </summary>
    /// <returns>Whether every deletion succeeded.</returns>
    public async Task<bool> ReconcileAccountAsync(GitAccount account, GitServerFindingsBuilder? findings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.RemoteId is not { } number)
        {
            return true;
        }

        // The server's tokens first, then the rows: a token is made only after its row is written,
        // so every token listed has its row by the time the rows are read.
        var listed = await server.ListTokensAsync(number, ct);
        var now = clock.GetUtcNow();
        await RetireAsync(account.UserId, now, ct);
        var rows = await db.GitTokens.AsNoTracking().Where(t => t.UserId == account.UserId).ToListAsync(ct);
        var byId = rows.ToDictionary(r => r.Id);
        var done = true;
        foreach (var token in listed)
        {
            var row = GitTokenRules.RowOf(token.Name) is { } id ? byId.GetValueOrDefault(id) : null;
            if (row is not null && Keeps(row, token, now))
            {
                continue;
            }

            done &= await DeleteAsync(number, token, ct);
            if (row is null)
            {
                findings?.TokenRemovedWithoutRow();
            }
        }

        return done;
    }

    /// <summary>
    /// The hourly sweep: every account's tokens against its rows; then the pending rows older than
    /// a minute, and the rows of tokens that ended more than ninety days ago, removed.
    /// </summary>
    /// <returns>Whether every deletion on the server succeeded.</returns>
    public async Task<bool> SweepAsync(GitServerFindingsBuilder? findings, CancellationToken ct)
    {
        var done = true;
        var accounts = await db.GitAccounts.AsNoTracking()
            .Where(a => a.State == GitAccountState.Active && a.RemoteId != null)
            .ToListAsync(ct);
        foreach (var account in accounts)
        {
            try
            {
                done &= await ReconcileAccountAsync(account, findings, ct);
            }
            catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
            {
                logger.LogWarning("A git account's tokens could not be swept ({Failure})", e.Failure);
                done = false;
            }
        }

        await PruneRowsAsync(ct);
        return done;
    }

    /// <summary>
    /// Takes out of the live rows — those the cap, the label and the list count — the person's tokens
    /// whose date has come, marked revoked as of that date, and the pending rows older than a minute,
    /// whose token was never confirmed. Their label is free again at once; the token on the server, if
    /// any, is deleted by the sweep or the reconciliation; the rows themselves go when they are pruned.
    /// </summary>
    private async Task RetireAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await db.GitTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, t => (DateTimeOffset?)t.ExpiresAt), ct);
        var pendingBefore = now - GitTokenRules.PendingGrace;
        await db.GitTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.RemoteId == null && t.CreatedAt < pendingBefore)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>
    /// Removes pending rows older than a minute and the rows of tokens ended long ago — ended by
    /// revocation or by their date, whichever came first: a row retired on its date carries that date
    /// as its revocation, and either says when the token stopped working.
    /// </summary>
    public async Task PruneRowsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var pendingBefore = now - GitTokenRules.PendingGrace;
        var endedBefore = now - GitTokenRules.EndedRowsKept;
        var stale = await db.GitTokens
            .Where(t => (t.RemoteId == null && t.CreatedAt < pendingBefore)
                || (t.RevokedAt != null && t.RevokedAt < endedBefore)
                || t.ExpiresAt < endedBefore)
            .ToListAsync(ct);
        db.GitTokens.RemoveRange(stale);
        await db.SaveChangesAsync(ct);
    }

    // What a pending row whose token could not be made is labelled meanwhile: carrying the row's own
    // id, so it takes no label the person will type again.
    private static string UnmadeLabel(Guid rowId)
    {
        var label = $"(not made) {rowId:N}";
        return label.Length <= GitTokenRules.LabelMaxLength ? label : label[..GitTokenRules.LabelMaxLength];
    }

    // A token a row keeps: the row's own, confirmed, unrevoked and not ended — or the one being
    // made under a pending row that is not yet a minute old.
    private static bool Keeps(GitToken row, GitRemoteToken token, DateTimeOffset now) =>
        row.RevokedAt is null
        && row.ExpiresAt > now
        && (row.RemoteId == token.Id || (row.RemoteId is null && now - row.CreatedAt < GitTokenRules.PendingGrace));

    private async Task<bool> DeleteAsync(long account, GitRemoteToken token, CancellationToken ct)
    {
        try
        {
            await server.DeleteTokenAsync(account, token.Id, ct);
            return true;
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            return true;
        }
        catch (GitServerException e) when (e.Failure != GitServerFailure.Unreachable)
        {
            logger.LogWarning("A git token could not be deleted on the git server ({Failure})", e.Failure);
            return false;
        }
    }

    // Told to the person whose token it is, about their own account: nothing else to open.
    private void Notify(Guid userId, string template, string tokenName) =>
        NotificationQueue.Enqueue(
            db, userId, NotificationCategory.SecurityAlerts, template,
            new Dictionary<string, string> { ["tokenName"] = tokenName });
}
