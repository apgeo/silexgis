// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// What the last reconciliation found on the git server that SilexGIS did not make, kept in the
/// state row for the administration page: names of things on the git server and counts — nothing
/// of a cave.
/// </summary>
/// <param name="UnknownAccounts">Accounts no row names that are not SilexGIS's own leftovers: their sign-in is forbidden, and the machine never deletes them.</param>
/// <param name="UnownedRepositories">Repositories SilexGIS did not make, as owner/name: closed, never deleted.</param>
/// <param name="TokensRemoved">Tokens deleted because no live row named them.</param>
/// <param name="AccountsRenamedBack">Accounts found under another name than their row's, and renamed back.</param>
/// <param name="UnownedTold">The repositories SilexGIS did not make that the full administrators have been told of.</param>
/// <param name="RepositoryCollaborators">For each hosted repository, how many accounts the last run let in.</param>
/// <param name="PushLists">For each branch a hosted link builds, as repository:branch, how many people the last run let push it besides SilexGIS.</param>
public sealed record GitServerFindings(
    IReadOnlyList<string> UnknownAccounts,
    IReadOnlyList<string> UnownedRepositories,
    int TokensRemoved,
    int AccountsRenamedBack,
    IReadOnlyList<string>? UnownedTold = null,
    IReadOnlyDictionary<string, int>? RepositoryCollaborators = null,
    IReadOnlyDictionary<string, int>? PushLists = null)
{
    public static GitServerFindings None { get; } = new([], [], 0, 0, [], new Dictionary<string, int>(), new Dictionary<string, int>());

    /// <summary>The key of a branch's push list: a branch's name holds no colon.</summary>
    public static string PushListKey(string repository, string branch) => repository + ":" + branch;

    /// <summary>How many people the last run let push <paramref name="branch"/> of <paramref name="repository"/>, besides SilexGIS.</summary>
    public int PushListCount(string repository, string branch) =>
        PushLists?.GetValueOrDefault(PushListKey(repository, branch)) ?? 0;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static GitServerFindings Read(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return None;
        }

        try
        {
            var read = JsonSerializer.Deserialize<GitServerFindings>(stored, Json);
            return read is null
                ? None
                : new GitServerFindings(
                    read.UnknownAccounts ?? [],
                    read.UnownedRepositories ?? [],
                    read.TokensRemoved,
                    read.AccountsRenamedBack,
                    read.UnownedTold ?? [],
                    read.RepositoryCollaborators ?? new Dictionary<string, int>(),
                    read.PushLists ?? new Dictionary<string, int>());
        }
        catch (JsonException)
        {
            return None;
        }
    }

    public string Write() => JsonSerializer.Serialize(this, Json);
}
