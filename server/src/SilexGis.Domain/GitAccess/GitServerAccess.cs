// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.GitAccess;

/// <summary>A link that builds a hosted repository, as the access rule needs it: which branch it builds, and whether only SilexGIS may push it.</summary>
public sealed record GitAccessLink(Guid ProjectId, string Branch, bool ProtectBranch);

/// <summary>What an account holds on one link that builds the repository, asked as the API would answer it that minute.</summary>
/// <param name="Draft">Always false until drafts exist.</param>
public sealed record GitLinkStanding(bool See, bool Logs, bool EditSource, bool Draft)
{
    public static readonly GitLinkStanding Nothing = new(false, false, false, false);
}

/// <summary>One git account, as the access rule of one repository needs it.</summary>
/// <param name="Account">The git server's number for the account.</param>
/// <param name="State">The git account's own row.</param>
/// <param name="Standing">Where the SilexGIS account behind it stands: open, suspended for a while, or closed.</param>
/// <param name="PlacesEveryCave">Whether the account sees the exact position of every cave in the repository's set.</param>
/// <param name="Links">What the account holds on each link that builds the repository, by link; a link missing here is held not at all.</param>
public sealed record GitAccessCandidate(
    long Account,
    GitAccountState State,
    GitAccountStanding Standing,
    bool PlacesEveryCave,
    IReadOnlyDictionary<Guid, GitLinkStanding> Links);

/// <summary>Who the git server should let into one repository: each account's level, and who may push each branch a link builds.</summary>
/// <param name="Levels">Every account given, with its level; <see cref="GitCollaboration.None"/> for those let in nowhere.</param>
/// <param name="PushLists">For each branch a link builds, the accounts that may push it besides the service account, in number order.</param>
public sealed record GitDesiredAccess(
    IReadOnlyDictionary<long, GitCollaboration> Levels,
    IReadOnlyDictionary<string, IReadOnlyList<long>> PushLists);

/// <summary>
/// The rule of who the git server lets into a hosted repository — the one home of it, asked by the
/// reconciliation for every account and by an account's own page for itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read</b> needs everything at once: the git account in use, its SilexGIS account not closed,
/// the exact position of every cave the repository has ever held, and See and Logs on <b>every</b>
/// link that builds it. A clone is the whole history and is kept for good, so whoever could not read
/// one of those links' builds and logs — or place one of those caves — must not clone what they
/// were made from. <b>Write</b> is Read and, besides, the right to change where one of the links
/// fetches from (or, once drafts exist, to make a draft of one).
/// </para>
/// <para>
/// A suspended account keeps its level: the git server refuses it meanwhile by its sign-in, and
/// nothing has to be rebuilt when the lock ends. A closing or pending git account has none.
/// </para>
/// <para>
/// <b>Who may push a branch</b> a link builds: the writers who may change the source of
/// <b>every</b> link that builds it — and nobody when one of those links lets only SilexGIS push.
/// The service account is on every list and is not part of the answer.
/// </para>
/// </remarks>
public static class GitServerAccess
{
    public static GitDesiredAccess Desired(IReadOnlyList<GitAccessLink> links, IReadOnlyList<GitAccessCandidate> accounts)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(accounts);
        var levels = new Dictionary<long, GitCollaboration>();
        foreach (var account in accounts)
        {
            levels[account.Account] = LevelOf(links, account);
        }

        var pushLists = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        foreach (var branch in links.GroupBy(l => l.Branch, StringComparer.Ordinal))
        {
            var building = branch.ToList();
            pushLists[branch.Key] = building.Any(l => l.ProtectBranch)
                ? []
                : [.. accounts
                    .Where(a => levels[a.Account] == GitCollaboration.Write
                        && building.All(l => Of(a, l).EditSource))
                    .Select(a => a.Account)
                    .Distinct()
                    .Order()];
        }

        return new GitDesiredAccess(levels, pushLists);
    }

    private static GitCollaboration LevelOf(IReadOnlyList<GitAccessLink> links, GitAccessCandidate account)
    {
        if (links.Count == 0
            || account.State != GitAccountState.Active
            || account.Standing == GitAccountStanding.Closed
            || !account.PlacesEveryCave
            || !links.All(l => Of(account, l) is { See: true, Logs: true }))
        {
            return GitCollaboration.None;
        }

        return links.Any(l => Of(account, l) is { EditSource: true } or { Draft: true })
            ? GitCollaboration.Write
            : GitCollaboration.Read;
    }

    private static GitLinkStanding Of(GitAccessCandidate account, GitAccessLink link) =>
        account.Links.TryGetValue(link.ProjectId, out var standing) ? standing : GitLinkStanding.Nothing;
}
