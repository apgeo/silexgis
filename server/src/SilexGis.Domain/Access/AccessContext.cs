// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;

namespace SilexGis.Domain.Access;

/// <summary>
/// The caller's authorization context, resolved once per request: identity from the
/// bearer token; memberships and the reachable access entries from the database.
/// Tokens never carry entries — they go stale the moment a ruleset is edited.
/// Pure data plus a cached flattening; the evaluator and both filter twins consume it.
/// </summary>
public sealed class AccessContext(
    Guid userId,
    bool isFullAdmin,
    IReadOnlyList<Guid> cavingGroupIds,
    IReadOnlyList<AccessEntrySnapshot> entries,
    Func<IReadOnlyDictionary<Guid, AccessAction>>? documentsWithheldByCaveDeny = null,
    Func<DrawingDocuments>? documentsWithheldAsDrawings = null)
{
    private readonly Lazy<IReadOnlyDictionary<Guid, AccessAction>>? withheldDocuments =
        documentsWithheldByCaveDeny is null ? null : new(documentsWithheldByCaveDeny);

    private readonly Lazy<DrawingDocuments>? withheldDrawings =
        documentsWithheldAsDrawings is null ? null : new(documentsWithheldAsDrawings);

    private readonly ConcurrentDictionary<(AccessDomain Domain, AccessAction Action), AccessFilterSet> filterSets = new();

    public Guid UserId { get; } = userId;

    /// <summary>Member of the protected Full Administrators group (directly or through
    /// a caving group). The evaluator short-circuits on this before any entry is
    /// consulted, which is what makes the group unreachable by deny.</summary>
    public bool IsFullAdmin { get; } = isFullAdmin;

    /// <summary>The caving groups the caller belongs to, via their caver row. An
    /// account-less caver contributes nothing here — there is deliberately no path from
    /// a caver row to this context.</summary>
    public IReadOnlyList<Guid> CavingGroupIds { get; } = cavingGroupIds;

    /// <summary>Every access entry that reaches the caller: direct entries naming them
    /// or one of their caving groups, plus every entry of the permission groups they are
    /// in — directly, through a caving group, or the implicit All Users membership.</summary>
    public IReadOnlyList<AccessEntrySnapshot> Entries { get; } = entries;

    /// <summary>
    /// The documents that belong only to caves a deny reaching the caller covers, each with the
    /// actions it is withheld for (the rule: <see cref="CaveDenyReach"/>). Which documents those
    /// are is a fact of storage the pure rule cannot read, so whoever builds the context hands it
    /// the way to find out; it is asked once, by the first question about a document, and a
    /// request that asks none — a map tile, a list of caves — never pays for it. Empty for every
    /// caller no cave deny reaches, which is nearly all of them.
    /// </summary>
    public IReadOnlyDictionary<Guid, AccessAction> DocumentsWithheldByCaveDeny =>
        withheldDocuments?.Value ?? System.Collections.ObjectModel.ReadOnlyDictionary<Guid, AccessAction>.Empty;

    /// <summary>Whether a cave deny withholds this document from the caller for this action.</summary>
    public bool WithholdsDocument(Guid documentId, AccessAction action) =>
        DocumentsWithheldByCaveDeny.TryGetValue(documentId, out var withheld) && (withheld & action) != 0;

    /// <summary>
    /// The documents that draw a cave the caller may not read or place: the files of the vector layers and
    /// map sheets the caller is not shown for that reason, and the drawings a linked repository publishes.
    /// Withheld for every action, as a layer or a sheet is. Resolved like the documents a cave deny
    /// withholds — by whoever builds the context, once, at the first question about a document.
    /// </summary>
    public DrawingDocuments DocumentsWithheldAsDrawings => withheldDrawings?.Value ?? DrawingDocuments.None;

    /// <summary>The flattened (domain, action) slice for the filter twins, cached per
    /// context. <paramref name="action"/> must be a single flag.</summary>
    public AccessFilterSet For(AccessDomain domain, AccessAction action) =>
        filterSets.GetOrAdd((domain, action), key =>
        {
            var set = AccessFilterSet.Build(Entries, key.Domain, key.Action);
            if (key.Action != AccessAction.Read
                && For(key.Domain, AccessAction.Read) is { HoldsDeny: true } read)
            {
                set = set with { WithheldByRead = read };
            }

            return key.Domain == AccessDomain.Documents
                && (DocumentsWithheldByCaveDeny.Count > 0 || !DocumentsWithheldAsDrawings.IsEmpty)
                ? set with
                {
                    // No rule written on such a document opens it, so both filter twins are given none:
                    // the withheld band below then refuses it, whatever else would have admitted it.
                    AllowObjectIds = [.. set.AllowObjectIds.Where(id => !DocumentsWithheldAsDrawings.Published.Contains(id))],
                    WithheldObjectIds =
                    [
                        .. DocumentsWithheldByCaveDeny
                            .Where(d => (d.Value & key.Action) != 0)
                            .Select(d => d.Key)
                            .Union(DocumentsWithheldAsDrawings.Uploaded)
                            .Union(DocumentsWithheldAsDrawings.Published),
                    ],
                }
                : set;
        });
}

/// <summary>The documents a caller is refused because of a cave they draw.</summary>
/// <param name="Uploaded">
/// The files of layers and map sheets somebody uploaded and tied to a cave, the caller's own left out: a
/// rule written on the document still decides it, as its owner's wish about their own file.
/// </param>
/// <param name="Published">
/// What a linked repository writes — the files of its layers and sheets, and its documents — whoever owns
/// them: the owner is only whoever published first, and later publications, by other people and over other
/// caves, add their files to the same document. So nothing opens one, neither owning it nor a rule written
/// on it.
/// </param>
public sealed record DrawingDocuments(IReadOnlySet<Guid> Uploaded, IReadOnlySet<Guid> Published)
{
    public static readonly DrawingDocuments None = new(
        System.Collections.Frozen.FrozenSet<Guid>.Empty, System.Collections.Frozen.FrozenSet<Guid>.Empty);

    public bool IsEmpty => Uploaded.Count == 0 && Published.Count == 0;
}

/// <summary>Resolves the current request's <see cref="AccessContext"/> (null when
/// anonymous — anonymous callers reach no evaluator).</summary>
public interface IAccessContextAccessor
{
    Task<AccessContext?> GetAsync(CancellationToken ct = default);
}
