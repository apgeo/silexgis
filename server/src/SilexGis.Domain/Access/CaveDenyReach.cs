// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Access;

/// <summary>
/// How far a deny written on a cave reaches beyond the feature tree: to the documents that belong
/// to the cave. The feature half of the rule — the cave's entrances, leads and places — is
/// <see cref="AccessEntrySnapshot.ReachesCaveContents"/>; this is the same rule carried to the
/// things that hang on those features from another access domain.
/// </summary>
/// <remarks>
/// <para>
/// A document attached to a cave, a drawing a survey upload made of it, the files of its 3D model
/// or point cloud, a photograph taken in it and a document a pipeline published into it are the
/// cave's as much as its entrances are. Each carries an audience of its own, often copied from the
/// cave when it was made, and the seeded editors hold a domain-wide read over documents; so a deny
/// that stopped at the feature tree left every one of them open to the person it was written for.
/// </para>
/// <para>
/// What belongs to a cave is decided by the document's ties: every feature a file of any of its
/// versions is attached to, every other object it is attached to, and the cave a survey source, a survey
/// upload, a survey model, a map sheet or a pipeline slot names it for. A document is withheld for
/// an action only when it has at least one tie and every tie is a feature that action is denied
/// on through a cave deny. One tie anywhere else — a trip, a camp, a cave the caller may read —
/// keeps the document: it is no longer only the denied cave's, and what is redacted then is the
/// link to the cave, which every route that names attachment targets already asks of the feature.
/// </para>
/// <para>
/// A report written up for a trip or a camp and filed on it is decided the other way round, by
/// the caves it names rather than by what it hangs on: one denied cave among them withholds it
/// (<see cref="WithheldOverNamed"/>). The trip or camp itself stays, with the cave's link redacted.
/// A drawing saved out of a linked repository's build is decided so as well, by the caves the build
/// covered: the one file may show them all.
/// </para>
/// <para>
/// It decides at the collection level, below a rule written on the document itself and above every
/// domain-wide allow, ownership and audience — the place a cave deny takes over the cave's own
/// parts. Full administrators stay above it.
/// </para>
/// </remarks>
public static class CaveDenyReach
{
    /// <summary>The single flags a cave deny can carry, walked one at a time.</summary>
    private static readonly AccessAction[] Flags =
        [.. Enum.GetValues<AccessAction>().Where(a => a != AccessAction.None)];

    /// <summary>
    /// The actions a cave deny reaching the caller decides as refused on one feature: the actions
    /// of every cave deny whose cave is in the feature's ancestry, less those a rule written on
    /// the feature itself decides — an allow on the feature keeps the feature, a deny on it
    /// refuses it all the same. The feature's own row counts as its ancestry, so a deny on the
    /// cave reaches the cave.
    /// </summary>
    public static AccessAction DeniedOnFeature(
        Guid featureId, IReadOnlyCollection<Guid> ancestorIds, IReadOnlyList<AccessEntrySnapshot> entries)
    {
        ArgumentNullException.ThrowIfNull(ancestorIds);
        ArgumentNullException.ThrowIfNull(entries);

        var reached = AccessAction.None;
        foreach (var entry in entries)
        {
            if (entry.ReachesCaveContents
                && (entry.ScopeFeatureId == featureId || ancestorIds.Contains(entry.ScopeFeatureId!.Value)))
            {
                reached |= entry.Actions;
            }
        }

        if (reached == AccessAction.None)
        {
            return AccessAction.None;
        }

        var denied = AccessAction.None;
        foreach (var action in Flags)
        {
            if ((reached & action) == 0)
            {
                continue;
            }

            var own = entries.Where(e => e.Domain == AccessDomain.Features
                && e.ScopeKind == AccessScopeKind.Object
                && e.ScopeFeatureId == featureId
                && (e.Actions & action) != 0).ToList();
            if (own.Count == 0 || own.Any(e => e.Effect == AccessEffect.Deny))
            {
                denied |= action;
            }
        }

        return denied;
    }

    /// <summary>
    /// The actions a document is withheld for, given what each of its ties denies: the actions
    /// every tie denies. No ties at all, or any tie that denies nothing (an object that is not a
    /// feature, a feature no cave deny reaches), withholds nothing.
    /// </summary>
    public static AccessAction WithheldOverTies(IEnumerable<AccessAction> deniedPerTie)
    {
        ArgumentNullException.ThrowIfNull(deniedPerTie);
        AccessAction? withheld = null;
        foreach (var denied in deniedPerTie)
        {
            withheld = (withheld ?? denied) & denied;
            if (withheld == AccessAction.None)
            {
                return AccessAction.None;
            }
        }

        return withheld ?? AccessAction.None;
    }

    /// <summary>
    /// The actions a written-up report, or a drawing saved out of a build, is withheld for, given what each cave it names denies: the
    /// actions any one of them denies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A report filed on a trip or a camp is the opposite case to an attachment. It hangs on the
    /// trip, which the denied person may still read, so by its ties alone it is theirs; but it is
    /// an account of the trip, and an account of a trip into a cave says what was found in that
    /// cave. The cave's link on the trip is redacted on every live read; a file cannot redact a
    /// paragraph of itself. So for a report what counts is what it names, not what it hangs on,
    /// and one denied cave among those named is enough: the report states that cave's passages to
    /// whoever opens it, whatever else it also states.
    /// </para>
    /// <para>
    /// What a report names is what the trip names — the caves and the places inside them its roles
    /// name, and for a camp those of every trip it gathered — as the record stands when the
    /// question is asked. A cave taken off a trip after its report was filed is no longer counted,
    /// although the file still describes it.
    /// </para>
    /// </remarks>
    public static AccessAction WithheldOverNamed(IEnumerable<AccessAction> deniedPerNamedCave)
    {
        ArgumentNullException.ThrowIfNull(deniedPerNamedCave);
        var withheld = AccessAction.None;
        foreach (var denied in deniedPerNamedCave)
        {
            withheld |= denied;
        }

        return withheld;
    }

    /// <summary>
    /// The cave denies reaching the caller for one action — what a document withheld through
    /// them is decided by, and what the explainer names.
    /// </summary>
    public static IEnumerable<AccessEntrySnapshot> Deciding(AccessContext ctx, AccessAction action)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Entries.Where(e => e.ReachesCaveContents && (e.Actions & action) != 0);
    }
}
