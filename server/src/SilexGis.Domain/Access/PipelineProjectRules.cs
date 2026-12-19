// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Access;

/// <summary>What somebody asks to do with a linked repository, each answered by one action on the link.</summary>
public enum PipelineRight
{
    /// <summary>See the link, its builds, their steps, problems and warnings.</summary>
    See,

    /// <summary>Change the link's settings: its name, its definition, watching, its audience and club.</summary>
    Edit,

    /// <summary>Change where the link fetches from: the address, the branch, the user name, the token.</summary>
    EditSource,

    /// <summary>Stop a build.</summary>
    Operate,

    /// <summary>Start a build, or run one again.</summary>
    Build,

    /// <summary>Read a step's log and the tool output a build kept.</summary>
    Logs,

    /// <summary>Grant rights on the link, and hand it over.</summary>
    Manage,

    /// <summary>Remove the link; the survey it built and its versions stay.</summary>
    Unlink,
}

/// <summary>
/// The rights over a linked repository: which action on the link each request needs, which
/// requests need Write on the cave as well, and which actions the link's domain takes at all.
/// The single home of the rule — the slice's access helper, the answer's flags, the entry rule and
/// the owner's fitness all read it.
/// </summary>
/// <remarks>
/// <para>
/// Two requests need Write on the cave on top of the link's own right. Starting a build, because
/// its last step writes a survey version of the cave, and that is a change of the cave whoever
/// holds the link. Changing the source, because the link's address is what its owner vouches for
/// and its token is the owner's key: somebody who may edit the link but not the cave could
/// otherwise point it at a repository of their own and have the watch write a survey version of a
/// cave they may not change, in the owner's name. Editing the settings — which file of the vouched
/// repository is compiled, at which scale, into what — is no stronger than pushing to that
/// repository, and stopping a build writes nothing, so neither needs the cave's Write.
/// </para>
/// <para>
/// Share is taken by the domain and gates nothing yet: it is held back for publishing a build. It
/// is in no starter set, and only ownership and full administration hold it until a grant names
/// it. Create and ViewExactLocation are not taken: linking a repository is a change of the cave,
/// asked of the cave, and a link has no position of its own to show.
/// </para>
/// </remarks>
public static class PipelineProjectRules
{
    /// <summary>
    /// Automatic builds are paused because the owner could not build the link by hand now. Also
    /// the refusal of a hand-over to an account that could not.
    /// </summary>
    public const string OwnerUnfitCode = "pipeline_project.owner_unfit";

    /// <summary>
    /// Automatic builds are off because the link was given to its cave's owner when the account
    /// that linked it no longer existed, and nobody who owns it has switched them on since.
    /// </summary>
    public const string OwnerUnconfirmedCode = "pipeline_project.owner_unconfirmed";

    /// <summary>The actions an entry over linked repositories may carry.</summary>
    public const AccessAction GrantableActions =
        AccessAction.Read | AccessAction.Write | AccessAction.Execute | AccessAction.Delete
        | AccessAction.ManagePermissions | AccessAction.Share;

    /// <summary>
    /// What owning a link gives on it: every action the domain takes. Handing a link over is
    /// therefore a grant of all of these, and is bounded like one.
    /// </summary>
    public const AccessAction OwnerActions = GrantableActions;

    /// <summary>
    /// What a group that works with a cave's content is given over links where it is given
    /// anything by default: see, edit, build, stop and read logs — never unlink, grant, hand over
    /// or publish, which stay with the owner and whoever the owner chooses.
    /// </summary>
    public const AccessAction StarterActions = AccessAction.Read | AccessAction.Write | AccessAction.Execute;

    /// <summary>The action on the link that <paramref name="right"/> needs.</summary>
    public static AccessAction ActionFor(PipelineRight right) => right switch
    {
        PipelineRight.See => AccessAction.Read,
        PipelineRight.Edit => AccessAction.Write,
        PipelineRight.EditSource => AccessAction.Write,
        PipelineRight.Operate => AccessAction.Execute,
        PipelineRight.Build => AccessAction.Execute,
        PipelineRight.Logs => AccessAction.Execute,
        PipelineRight.Manage => AccessAction.ManagePermissions,
        PipelineRight.Unlink => AccessAction.Delete,
        _ => throw new ArgumentOutOfRangeException(nameof(right), right, "Not a right over a linked repository."),
    };

    /// <summary>Whether <paramref name="right"/> also needs Write on the link's cave.</summary>
    public static bool NeedsCaveWrite(PipelineRight right) =>
        right is PipelineRight.Build or PipelineRight.EditSource;

    /// <summary>
    /// The audience a link takes from its cave: the cave's own, except that a public cave gives
    /// every signed-in account, because nothing about a linked repository is shown to a visitor
    /// without an account.
    /// </summary>
    public static Visibility AudienceFromCave(Visibility cave) =>
        cave == Visibility.Public ? Visibility.Authenticated : cave;

    /// <summary>
    /// Whether a link's audience reaches people its cave's does not: a wider audience than the
    /// cave's — every signed-in account over a club or nobody, a club over nobody — or a club other
    /// than the cave's. The audience is copied from the cave once and is not kept in step with it,
    /// so a cave narrowed later leaves its links wider until somebody narrows them too. Nobody
    /// reads a link they cannot place the cave of, so this is a matter of whom the link is
    /// offered to, not of what it discloses.
    /// </summary>
    public static bool AudienceWiderThanCave(
        Visibility link, Guid? linkCavingGroupId, Visibility cave, Guid? caveCavingGroupId)
    {
        var caveAudience = AudienceFromCave(cave);
        return link > caveAudience
            // A club's entry covers the links bound to it whatever their audience, so a link bound
            // to another club than the cave's reaches that club's members even when it is private.
            || (linkCavingGroupId is { } club && club != caveCavingGroupId);
    }
}
