// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SilexGis.Domain.GitAccess;

/// <summary>
/// The names of accounts and repositories on the installation's git server: which are accepted,
/// and what SilexGIS proposes when a person has typed nothing yet.
/// </summary>
/// <remarks>
/// <para>
/// An account's name is chosen by its owner and seen by everybody who collaborates on the same
/// repository, so it is checked here before the server is asked: a name the server would refuse
/// answers a validation error of SilexGIS's own and never the server's sentence, which can quote
/// what it refused.
/// </para>
/// <para>
/// The git server keeps a list of names that are paths of its own pages (<c>admin</c>,
/// <c>explore</c>, <c>login</c> …) and refuses them for accounts. The list below holds every such
/// name that the pattern lets through, and a few more that would read as the installation's own:
/// refusing a name the server would have taken costs a person one more try, and taking one the
/// server refuses costs a failed request half-way through making an account.
/// </para>
/// <para>
/// A repository's name is typed by a person — never made from a cave's name — and is seen by the
/// repository's readers and by the installation's administrators.
/// </para>
/// </remarks>
public static partial class GitAccountRules
{
    public const int UsernameMinLength = 3;
    public const int UsernameMaxLength = 40;
    public const int RepositoryNameMinLength = 3;
    public const int RepositoryNameMaxLength = 60;

    /// <summary>Names the git server keeps for its own pages, or that would pass for the installation's own accounts.</summary>
    public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "admin", "api", "assets", "attachments", "avatar", "avatars", "captcha", "commits", "debug", "devtest",
        "error", "explore", "ghost", "issues", "login", "metrics", "milestones", "new", "notifications", "org",
        "pulls", "raw", "repo", "repo-avatars", "search", "user", "v2", "gitea-actions", "forgejo-actions",
        "administrator", "root", "git", "forgejo", "gitea", "silexgis", "silexgis-service", "service", "system",
    };

    /// <summary>
    /// Whether <paramref name="name"/> may be a git account's name: lower-case letters, digits and
    /// single hyphens, starting and ending with a letter or digit, three to forty characters, and
    /// not a reserved name — those of <see cref="ReservedNames"/> or of <paramref name="alsoReserved"/>
    /// (the installation's own service account and organisation).
    /// </summary>
    public static bool UsernameValid(string? name, IEnumerable<string>? alsoReserved = null) =>
        NameFitsPattern(name)
        && !ReservedNames.Contains(name!)
        && (alsoReserved is null || !alsoReserved.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Whether <paramref name="name"/> has the shape of an account's or an organisation's name, whether
    /// or not it is reserved: what the installation's own service account and organisation are held to.
    /// </summary>
    public static bool NameFitsPattern(string? name) =>
        name is not null && UsernamePattern().IsMatch(name) && !name.Contains("--", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="name"/> may be a repository's name in the organisation: the same
    /// characters as an account's, three to sixty of them.
    /// </summary>
    public static bool RepositoryNameValid(string? name) =>
        name is not null
        && RepositoryPattern().IsMatch(name)
        && !name.Contains("--", StringComparison.Ordinal);

    /// <summary>
    /// A name proposed from a person's display name: letters without their accents, lower case,
    /// everything else a hyphen, cut to the longest an account may have; <c>null</c> when nothing of
    /// the display name is left that the pattern takes, or the result is reserved — the person then
    /// types one.
    /// </summary>
    public static string? ProposeUsername(string? displayName, IEnumerable<string>? alsoReserved = null)
    {
        var slug = Slug(displayName, UsernameMaxLength);
        return slug is not null && UsernameValid(slug, alsoReserved) ? slug : null;
    }

    /// <summary>A repository name proposed from a link's name as the person typed it; <c>null</c> when nothing usable is left.</summary>
    public static string? ProposeRepositoryName(string? linkName)
    {
        var slug = Slug(linkName, RepositoryNameMaxLength);
        return slug is not null && RepositoryNameValid(slug) ? slug : null;
    }

    private static string? Slug(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(lower);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > max)
        {
            slug = slug[..max].TrimEnd('-');
        }

        return slug.Length >= UsernameMinLength ? slug : null;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]\\z")]
    private static partial Regex UsernamePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]\\z")]
    private static partial Regex RepositoryPattern();
}
