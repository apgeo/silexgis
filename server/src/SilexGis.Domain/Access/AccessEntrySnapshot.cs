// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Access;

/// <summary>
/// The immutable shape of one access entry as the evaluator consumes it — resolved into
/// the request's <see cref="AccessContext"/> once, so decisions never re-read storage.
/// Carries both homes so the explainer can name where a deciding rule came from.
/// </summary>
/// <param name="ScopeFeatureIsCave">
/// Whether the feature an Object-scope entry hangs on is a cave. A fact about the anchor, not
/// about the entry, so it is resolved when the caller's entries are loaded (the pure rule cannot
/// read the features table); false wherever nobody resolved it, which keeps an entry to its own
/// row — the narrower reading.
/// </param>
public sealed record AccessEntrySnapshot(
    long EntryId,
    Guid? PermissionGroupId,
    AccessSubjectKind? SubjectKind,
    Guid? SubjectId,
    AccessEffect Effect,
    AccessDomain Domain,
    AccessAction Actions,
    AccessScopeKind ScopeKind,
    Guid? ScopeFeatureId,
    Guid? ScopeId,
    FeatureKind? FeatureKind,
    long? FeatureTypeId,
    bool ScopeFeatureIsCave = false)
{
    /// <summary>
    /// A deny written on a cave reaches everything the cave contains. The cave is one record — its
    /// entrances, its centrelines, the leads and places filed inside it are parts of it, and an
    /// entrance's position is the cave's position — so "this person may not see this cave" cannot
    /// stop at the cave's own row while its parts stay open to the same person by their own
    /// addresses, through a domain-wide allow or the visibility they inherit from the cave.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It reaches the contents at the collection level, as a subtree deny rooted at the cave would:
    /// the cave itself is still decided by the entry at the object level, and a rule written on one
    /// of its parts (an allow on one entrance) is more specific and still decides that part. Every
    /// action the deny carries reaches, not only Read — a person refused editing a cave is refused
    /// editing its entrances too.
    /// </para>
    /// <para>
    /// Only a deny, and only on a cave. An allow on a cave stays an allow on the cave alone, as it
    /// always was: reach is widened only in the direction that withholds. A deny on any other
    /// feature — an area, a system — stays on that row; an area holds caves that are records of
    /// their own, and the subtree scope is how a rule over everything inside an area is written.
    /// </para>
    /// <para>
    /// This is the rule's one home: the evaluator matches it here and the flattened filter set adds
    /// the cave to its subtree-deny roots from here, which is how the EF and SQL filters carry it.
    /// The documents that belong to the cave, which are governed in another domain, are reached
    /// from the same entries by <see cref="CaveDenyReach"/>.
    /// </para>
    /// </remarks>
    public bool ReachesCaveContents =>
        ScopeFeatureIsCave
        && Effect == AccessEffect.Deny
        && Domain == AccessDomain.Features
        && ScopeKind == AccessScopeKind.Object
        && ScopeFeatureId is not null;
}
