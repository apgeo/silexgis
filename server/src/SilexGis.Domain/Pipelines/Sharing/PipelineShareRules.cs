// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Trips;

namespace SilexGis.Domain.Pipelines.Sharing;

/// <summary>
/// The rules of a linked repository's public share that need no database: whether a share may open
/// over the caves it is judged by, whether a full administrator opened it, whether it is still live,
/// whether the caves it was confirmed for are the caves the repository is bound to now, and its limits.
/// </summary>
/// <remarks>
/// <para>
/// A share serves a cave's passages over a coordinate grid to anybody who has its address, and what
/// was downloaded cannot be taken back. So a share opens only while no cave the repository is bound to
/// is under location protection, unless a person who may see exactly where each such cave is and may
/// share each named them all for this share, and still holds both rights; and only once a full
/// administrator has looked at it.
/// </para>
/// <para>
/// The second of those is a constant, in one place, so that the other answer stays possible without a
/// migration: the opening is one pair of columns a full administrator sets.
/// </para>
/// </remarks>
public static class PipelineShareRules
{
    /// <summary>
    /// Whether a share opens to the public only once a full administrator has opened it. True while
    /// what is checked about a share's files is only the caves its repository is bound to.
    /// </summary>
    public const bool AdministratorOpensShares = true;

    /// <summary>The most files one share lists.</summary>
    public const int MaxItems = 20;

    /// <summary>The longest title a share's page shows.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>The longest text a share's page shows.</summary>
    public const int MaxTextLength = 2000;

    /// <summary>The longest label an item shows instead of its file's name.</summary>
    public const int MaxLabelLength = 200;

    /// <summary>The longest token a public route looks up; anything longer is answered as unknown.</summary>
    public const int MaxTokenLength = 100;

    /// <summary>
    /// Whether the confirmation on a share was given for every one of <paramref name="protectedCaves"/>,
    /// the protected caves it is judged by. A share with no protected cave needs none. Whether whoever
    /// gave it still may is asked beside this.
    /// </summary>
    public static bool ConfirmationNames(
        IReadOnlyCollection<Guid> protectedCaves, DateTimeOffset? confirmedAt, IReadOnlyCollection<Guid> named)
    {
        ArgumentNullException.ThrowIfNull(protectedCaves);
        ArgumentNullException.ThrowIfNull(named);
        return protectedCaves.Count == 0 || (confirmedAt is not null && protectedCaves.All(named.Contains));
    }

    /// <summary>
    /// Whether what became of an output in a publication is a file that publication published: written
    /// into the cave, found there already, or given as a download. A withheld or failed one has a hash
    /// and a file in the store all the same, and was never published.
    /// </summary>
    public static bool WasPublished(PipelinePublishOutcome outcome) => outcome is PipelinePublishOutcome.Created
        or PipelinePublishOutcome.Updated or PipelinePublishOutcome.Unchanged or PipelinePublishOutcome.Download;

    /// <summary>Whether a share has been opened, as far as it needs to be: by a full administrator, unless none has to.</summary>
    public static bool Opened(DateTimeOffset? openedAt) => !AdministratorOpensShares || openedAt is not null;

    /// <summary>
    /// Whether a share is still live at <paramref name="now"/>: not withdrawn, not past its end date,
    /// and — when the installation sets a longest life — not older than that. The longest life is
    /// judged from when the share was made, at every read, so lowering it closes older shares.
    /// </summary>
    public static bool Live(
        DateTimeOffset? revokedAt, DateTimeOffset? expiresAt, DateTimeOffset createdAt, int maxLifetimeDays, DateTimeOffset now) =>
        revokedAt is null
        && (expiresAt is not { } end || end > now)
        && (maxLifetimeDays <= 0 || createdAt.AddDays(maxLifetimeDays) > now);

    /// <summary>
    /// Whether a share has ended by time rather than by a person: past its end date or its longest
    /// life. False for a withdrawn share, which <see cref="Live"/> refuses as well.
    /// </summary>
    public static bool Ended(DateTimeOffset? expiresAt, DateTimeOffset createdAt, int maxLifetimeDays, DateTimeOffset now) =>
        !Live(null, expiresAt, createdAt, maxLifetimeDays, now);

    /// <summary>
    /// Whether the caves a repository is bound to now are exactly the caves a share was confirmed for,
    /// in any order. A repository bound to one more cave, or unbound from one, is not the repository a
    /// person shared: a subset would let an unbinding reopen what a protected cave had closed.
    /// </summary>
    public static bool SameCaves(IEnumerable<Guid> now, IEnumerable<Guid> confirmed)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(confirmed);
        return new HashSet<Guid>(now).SetEquals(confirmed);
    }

    /// <summary>The latest end date a share made at <paramref name="now"/> may have; null when the installation sets none.</summary>
    public static DateTimeOffset? LatestEnd(int maxLifetimeDays, DateTimeOffset now) =>
        maxLifetimeDays > 0 ? now.AddDays(maxLifetimeDays) : null;

    /// <summary>
    /// A fresh token: the same kind, made the same way, as every other address this application hands
    /// to people without an account — 32 random bytes, base64url.
    /// </summary>
    public static string NewToken() => TripTrackingRules.NewShareToken();

    /// <summary>What a share is looked up by: SHA-256 of the token's characters, base64url. The token itself is never stored.</summary>
    public static string TokenHash(string token) => TripTrackingRules.ShareTokenHash(token);

    /// <summary>The longest slug an item's file address carries: the width of the column that keeps it.</summary>
    public const int MaxSlugLength = 40;

    /// <summary>The characters of a shortened default slug's ending that tell one target and output from another.</summary>
    private const int SlugHashLength = 8;

    /// <summary>
    /// Whether <paramref name="slug"/> may name an item in its file's address: lower-case letters and
    /// digits, single hyphens between them, at most <see cref="MaxSlugLength"/> characters.
    /// </summary>
    public static bool IsSlug(string? slug) =>
        !string.IsNullOrEmpty(slug) && slug.Length <= MaxSlugLength
        && slug[0] != '-' && slug[^1] != '-' && !slug.Contains("--", StringComparison.Ordinal)
        && slug.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// The slug an item gets when its maker gives none: its target and its output joined, which are
    /// unique together. A target and an output may each be forty characters long, so a pair too long
    /// for <see cref="MaxSlugLength"/> keeps the start of the joined text and ends with a few
    /// characters of its hash, which keep two such pairs apart.
    /// </summary>
    public static string DefaultSlug(string targetId, string outputId)
    {
        var joined = $"{targetId}-{outputId}";
        if (joined.Length <= MaxSlugLength)
        {
            return joined;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..SlugHashLength].ToLowerInvariant();
        var head = joined[..(MaxSlugLength - SlugHashLength - 1)].TrimEnd('-');
        return $"{head}-{hash}";
    }

    /// <summary>
    /// Whether the file a share's item serves now is the one a full administrator looked at: both
    /// hashes known and equal, case aside. A file served now that none was looked at for is not.
    /// </summary>
    public static bool SameFile(string? now, string? looked) =>
        now is not null && looked is not null && string.Equals(now, looked, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a presented token is worth looking up at all.</summary>
    public static bool IsPlausible(string? token) => !string.IsNullOrEmpty(token) && token.Length <= MaxTokenLength;
}

/// <summary>
/// Where a share stands, as the repository's card says it to the people who manage it: one word per
/// state, each with what brings the share back. Computed by the gate's own steps, so the card and the
/// public route never disagree.
/// </summary>
public static class PipelineShareStates
{
    /// <summary>
    /// The state as it is told to somebody who may not see one of the share's caves: every closing by
    /// a rule about its caves reads the same.
    /// </summary>
    public static string WithCaveWithheld(string state) =>
        state is ClosedProtected or ClosedConfirmationLapsed or ClosedCaveGone or ClosedCavesChanged ? Closed : state;

    public const string Open = "open";
    public const string WaitingForAdministrator = "waitingForAdministrator";
    public const string Withdrawn = "withdrawn";
    public const string Ended = "ended";

    /// <summary>A cave's location is protected and the share was not confirmed for that cave.</summary>
    public const string ClosedProtected = "closedProtected";

    /// <summary>It was confirmed for its protected caves, by somebody who no longer may.</summary>
    public const string ClosedConfirmationLapsed = "closedConfirmationLapsed";
    public const string ClosedCaveGone = "closedCaveGone";
    public const string ClosedCavesChanged = "closedCavesChanged";
    public const string ClosedAutomatic = "closedAutomatic";

    /// <summary>
    /// One of the caves' rules closed it, said to somebody who may not see one of its caves: which
    /// rule it was would tell them something of that cave.
    /// </summary>
    public const string Closed = "closed";
    public const string SwitchedOff = "switchedOff";

    /// <summary>Nothing it lists can be served.</summary>
    public const string Empty = "empty";
}

/// <summary>Where one file of a share stands.</summary>
public static class PipelineShareItemStates
{
    /// <summary>It is served.</summary>
    public const string Resolves = "resolves";

    /// <summary>Nothing of it is published now, its output is no longer built, or its files were removed.</summary>
    public const string NotPublished = "notPublished";

    /// <summary>What is published of it now is of a kind no share serves.</summary>
    public const string NotShareable = "notShareable";

    /// <summary>The cave's thing it was written into was replaced or deleted by hand.</summary>
    public const string ChangedByHand = "changedByHand";
}
