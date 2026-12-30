// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Which kind of project a pipeline builds. Stored as smallint; append, never renumber.</summary>
public enum PipelineProjectKind : short
{
    /// <summary>A Therion project kept in a git repository, built with its own configuration.</summary>
    Therion = 0,
}

/// <summary>How a link's releases reach its cave. Stored as smallint; append, never renumber.</summary>
public enum PipelinePublishMode : short
{
    /// <summary>A release waits until somebody publishes it.</summary>
    Manual = 0,

    /// <summary>A release of a change approved in SilexGIS is published by itself; any other waits.</summary>
    AfterApproval = 1,

    /// <summary>Every successful build of the branch is published by itself, with nobody looking.</summary>
    EveryBuild = 2,
}

/// <summary>
/// A git repository linked to a cave, built whenever the head of its branch changes or someone
/// asks, each build becoming the next version of one survey of the cave.
/// </summary>
/// <remarks>
/// <para>
/// The repository's address and read token are installation-specific and stay here, never in the
/// repository. The token is stored protected by the application's data-protection keys and is
/// never answered by the API; a form that edits the project can only replace it.
/// </para>
/// <para>
/// <see cref="Definition"/> is the project's configuration in the internal form a pipeline file
/// is parsed into — a versioned JSON object — so that the day a file in the repository may carry
/// it, what is stored here and what a run is planned from do not change shape.
/// </para>
/// <para>
/// A link carries an owner, a caving group and an audience, as other owned rows do: rights on the
/// link are its own, asked only of somebody who may place its cave exactly, because a Therion
/// project holds fixed points and its log can quote them. The owner is whom automatic builds act
/// as, and an account that owns a link cannot be deleted from under it.
/// </para>
/// </remarks>
public class PipelineProject : ITimestamped, IProtectedEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public PipelineProjectKind Kind { get; set; } = PipelineProjectKind.Therion;

    /// <summary>The cave the builds are versions of a survey of (FK to the cave subtype row).</summary>
    public Guid CaveFeatureId { get; set; }

    /// <summary>
    /// The survey each build becomes the next version of; made with the first build, and kept when
    /// the project is removed, with every version it holds.
    /// </summary>
    public Guid? CaveSurveyId { get; set; }

    /// <summary>A name for the project, shown on the cave page and given to its survey.</summary>
    public required string Name { get; set; }

    /// <summary>The repository's address, as git is given it.</summary>
    public required string RepositoryUrl { get; set; }

    /// <summary>The branch whose head is built.</summary>
    public required string Branch { get; set; }

    /// <summary>The user name sent with the token, for hosts that want one; null sends a fixed placeholder.</summary>
    public string? Username { get; set; }

    /// <summary>The read token, protected; null for a repository that needs none.</summary>
    public string? ProtectedToken { get; set; }

    /// <summary>The project's configuration: a pipeline definition in its JSON form.</summary>
    public string Definition { get; set; } = "{}";

    /// <summary>Whether the branch is watched; a project switched off is built only when asked.</summary>
    public bool Watching { get; set; } = true;

    /// <summary>The commit the last run was started for, whatever became of it; null before the first.</summary>
    public string? LastSeenCommit { get; set; }

    /// <summary>
    /// When the repository's address or branch was last changed; null when never. A build made
    /// before it built another repository's snapshot, or another branch's, and is not run again.
    /// </summary>
    public DateTimeOffset? SourceChangedAt { get; set; }

    /// <summary>When the branch was last looked at, for the poll's schedule.</summary>
    public DateTimeOffset? LastPolledAt { get; set; }

    /// <summary>
    /// Why the last look at the branch failed — a stable code — or null when it succeeded. Kept on
    /// the project rather than as a run, because a branch that could not be read built nothing.
    /// </summary>
    public string? PollErrorCode { get; set; }

    /// <summary>
    /// The most space this repository's builds may take, in bytes, set by a full administrator for
    /// this repository alone; null for the installation's per-repository limit.
    /// </summary>
    public long? StoreMaxBytes { get; set; }

    /// <summary>Who linked the repository, as a fact; not who owns it now.</summary>
    public Guid CreatedBy { get; set; }

    /// <summary>
    /// Whose link it is: who holds every right on it by owning it, and whom automatic builds act
    /// as. The account cannot be deleted while it owns a link.
    /// </summary>
    public Guid OwnerUserId { get; set; }

    /// <summary>The caving group the link is bound to, whose members work with it through their group's rights.</summary>
    public Guid? CavingGroupId { get; set; }

    /// <summary>Who sees the link without a grant; never <see cref="Visibility.Public"/>, as no link is shown to a visitor.</summary>
    public Visibility Visibility { get; set; } = Visibility.Private;

    /// <summary>
    /// The template the stored definition takes its sections from — its <c>extends</c> when it gives
    /// no sections of its own — or null. Kept beside the document so that "which links use this
    /// template" is a column read, not a scan of every document.
    /// </summary>
    public string? Template { get; set; }

    /// <summary>
    /// Why automatic builds are not running though nothing is wrong with the repository — a stable
    /// code — or null while they run. Separate from <see cref="PollErrorCode"/>, which says only why
    /// the last look at the branch failed.
    /// </summary>
    public string? WatchPausedCode { get; set; }

    /// <summary>When the pause began; null with <see cref="WatchPausedCode"/>.</summary>
    public DateTimeOffset? WatchPausedSince { get; set; }

    /// <summary>Whether releases wait for somebody to publish them, which is the default, or are published by themselves.</summary>
    public PipelinePublishMode PublishMode { get; set; } = PipelinePublishMode.Manual;

    /// <summary>
    /// The account automatic publishing runs as: whoever switched it on, or took it over. Null
    /// while it is off, and once that account is gone — then it pauses.
    /// </summary>
    public Guid? AutoPublishBy { get; set; }

    /// <summary>When automatic publishing was switched on, or passed to another account.</summary>
    public DateTimeOffset? AutoPublishSince { get; set; }

    /// <summary>The powers that account acknowledged for automatic publishing; emptied when the name moves.</summary>
    public string[] AutoPublishPowers { get; set; } = [];

    /// <summary>Why automatic publishing is not happening, as a stable code; null when nothing stops it.</summary>
    public string? PublishPausedCode { get; set; }

    public DateTimeOffset? PublishPausedSince { get; set; }

    /// <summary>
    /// The link's wiring to outside addresses, as JSON: the address keys its newest definition
    /// names for builds (<c>build</c>) and for publications (<c>publish</c>), and the keys somebody
    /// who may change the link allowed it to send to (<c>allowed</c>). Null tells nobody.
    /// </summary>
    /// <remarks>
    /// A key a repository's own file names is not allowed by being named: a commit can ask for an
    /// address, and only a person in the installation can let the link send to it.
    /// </remarks>
    public string? EventEndpoints { get; set; }

    /// <summary>
    /// The repository on the installation's own git server this link builds, or null for a
    /// repository at an address somebody typed. A hosted link stores no token: it is fetched from the
    /// server's internal address with a credential only the server's administration holds.
    /// </summary>
    public string? HostedRepository { get; set; }

    /// <summary>
    /// Who may push the link's branch on the installation's git server, where the branch is always
    /// protected: false, SilexGIS and the people who may change what the link builds; true, SilexGIS
    /// alone.
    /// </summary>
    public bool ProtectBranch { get; set; }

    /// <summary>
    /// Whether the commands its pipeline file gives may run on the server, in an image the operator
    /// offers. Set by a full administrator alone, and off again whenever the repository or its branch
    /// changes: it was allowed for the repository it was then.
    /// </summary>
    public bool CommandsAllowed { get; set; }

    /// <summary>Who allowed them; null while they are not allowed, and once that account is gone.</summary>
    public Guid? CommandsAllowedBy { get; set; }

    public DateTimeOffset? CommandsAllowedAt { get; set; }

    /// <summary>
    /// Whether a publication leaves a tag on its commit in the repository on the installation's own git
    /// server. Of no effect for a repository at an address: nothing is written to somebody else's host.
    /// </summary>
    public bool TagPublications { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
