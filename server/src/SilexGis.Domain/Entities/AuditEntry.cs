// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;

namespace SilexGis.Domain.Entities;

/// <summary>
/// Append-only audit record. EntityId is a string because audited
/// entities use mixed key types (uuid domain entities, bigint taxonomies); the
/// audit log is a trace, not a foreign-key relationship.
/// </summary>
public class AuditEntry
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    public Guid? UserId { get; set; }

    public required string Action { get; set; }

    public string? EntityType { get; set; }

    public string? EntityId { get; set; }

    /// <summary>
    /// CLR type + key of the entity whose timeline this row also belongs to (a child's
    /// parent, e.g. an entrance's cave). Null for root entities and legacy rows. Lets a
    /// parent's history query pick up its children's changes.
    /// </summary>
    public string? RootEntityType { get; set; }

    public string? RootEntityId { get; set; }

    /// <summary>Changed properties as JSON: { "prop": { "old": …, "new": … } } (jsonb).</summary>
    public string? Changes { get; set; }

    public IPAddress? Ip { get; set; }

    /// <summary>
    /// The logical action that wrote this row — one web request, one upload, one import, one
    /// restore, one undo, one job run. Every row the action wrote shares it. Null on rows written
    /// before the history named its source.
    /// </summary>
    public Guid? ChangeSetId { get; set; }

    /// <summary>What kind of action wrote this row. Null on rows written before it was recorded.</summary>
    public ChangeSource? Source { get; set; }

    /// <summary>
    /// The import batch this change belongs to — the upload or the import that made it, or the one
    /// an undo took back. What lets the rows a batch wrote be found again and reversed.
    /// </summary>
    public Guid? ImportBatchId { get; set; }
}

/// <summary>Well-known audit action names (extensible — string column by design).</summary>
public static class AuditActions
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Deleted = "deleted";
    public const string PermissionChanged = "permission_changed";

    /// <summary>
    /// An operator put a dead outbound message back in the queue by hand. Its own name because it
    /// is neither a change to a row somebody edited nor an automatic transition: it is a person
    /// deciding that a message somebody else was meant to receive should be attempted again.
    /// </summary>
    public const string NotificationRetried = "notification_retried";
    public const string Login = "login";

    /// <summary>
    /// An administrator switched off every second factor of somebody else's account. Its own name
    /// because account rows are deliberately not recorded field by field, and this is the act on
    /// one most worth reconstructing: whoever did it decided that somebody could, for a while, sign
    /// in with a password alone.
    /// </summary>
    public const string TwoFactorReset = "two_factor_reset";

    /// <summary>
    /// An administrator of accounts put an account's uploads under review, or took them out of it.
    /// Its own name for the reason <see cref="TwoFactorReset"/> has one: account rows are not
    /// recorded field by field, and who decided that somebody's uploads land unread, or no longer
    /// do, is worth being able to answer later.
    /// </summary>
    public const string UploadReviewMarked = "upload_review_marked";

    /// <summary>
    /// A sign-in through an external provider (Google, an OIDC issuer) proved the address of a
    /// local account nobody had confirmed, and took the account over: the address was marked
    /// confirmed and every way in the unproven holder had set up — the password, any provider
    /// sign-in linked before, any second factor, open sessions and access keys — was removed. Its own name because account rows are
    /// not recorded field by field, and this is the moment an account changed hands.
    /// </summary>
    public const string ExternalAccountLinked = "external_account_linked";

    /// <summary>
    /// Data left the installation as a file. Its own name because it is not a change to
    /// anything: nothing in the database is different afterwards, and yet it is the act most
    /// worth being able to reconstruct later — a file outlives every permission check that
    /// produced it, so "who took what, and what did they choose to do with the positions they
    /// were not allowed to disclose" has to be answerable from the record rather than from
    /// whoever still remembers.
    /// </summary>
    public const string Exported = "exported";

    /// <summary>
    /// An administrator deleted one group of what the storage report offers — superseded scan
    /// products, leftover work directories, older survey versions' outputs, expired transfers —
    /// in one confirmed act. Its own name because the rows it removes are many and of several
    /// kinds, and the question later is "who decided to give that room back, and how much was it".
    /// </summary>
    public const string StorageReclaimed = "storage_reclaimed";

    // Acts on an account. Account rows are not recorded field by field (they hold password hashes,
    // security stamps and recovery codes), so what happened to one is recorded as a named act,
    // with the non-secret values it moved where there are any.

    /// <summary>An administrator created an account (and sent its invitation).</summary>
    public const string AccountCreated = "account_created";

    /// <summary>Somebody registered an account for themselves.</summary>
    public const string AccountRegistered = "account_registered";

    /// <summary>An administrator sent an account that was never entered a new invitation.</summary>
    public const string AccountInvited = "account_invited";

    /// <summary>An administrator locked an account, or unlocked it.</summary>
    public const string AccountLocked = "account_locked";

    public const string AccountUnlocked = "account_unlocked";

    /// <summary>An administrator deleted an account.</summary>
    public const string AccountDeleted = "account_deleted";

    /// <summary>The holder changed their sign-in name.</summary>
    public const string UsernameChanged = "username_changed";

    /// <summary>The holder changed their password, knowing the old one.</summary>
    public const string PasswordChanged = "password_changed";

    /// <summary>A password was set through an emailed reset link.</summary>
    public const string PasswordReset = "password_reset";

    /// <summary>An invited person chose their first password through the invitation link.</summary>
    public const string InvitationAccepted = "invitation_accepted";

    /// <summary>The holder confirmed a new address.</summary>
    public const string EmailChanged = "email_changed";

    /// <summary>The holder confirmed a new phone number, or removed theirs.</summary>
    public const string PhoneChanged = "phone_changed";

    /// <summary>The holder switched a second factor on or off, or changed which one is asked first.</summary>
    public const string TwoFactorChanged = "two_factor_changed";

    /// <summary>The holder replaced their recovery codes.</summary>
    public const string RecoveryCodesRegenerated = "recovery_codes_regenerated";

    /// <summary>A sign-in through an external provider was added to an account, or removed from it.</summary>
    public const string ExternalLoginLinked = "external_login_linked";

    public const string ExternalLoginUnlinked = "external_login_unlinked";

    // Acts on what leaves a linked repository. The rows they change hold a secret, a credential in
    // an address, or what a person ticked, so each is recorded by hand as a named act, with the
    // non-secret values it moved.

    /// <summary>An outside address for webhooks was defined, changed, given a new secret, paused, resumed or removed.</summary>
    public const string WebhookEndpointChanged = "webhook_endpoint_changed";

    /// <summary>A linked repository was allowed to tell an outside address, or that was taken back.</summary>
    public const string LinkWebhookAllowed = "link_webhook_allowed";

    /// <summary>The files that join a survey to a linked repository's project were downloaded.</summary>
    public const string PipelineJoinDownloaded = "pipeline_join_downloaded";

    /// <summary>A public share of a repository's files was made, changed, confirmed or withdrawn.</summary>
    public const string PipelineShareChanged = "pipeline_share_changed";

    /// <summary>A full administrator opened a public share to the public.</summary>
    public const string PipelineShareOpened = "pipeline_share_opened";

    /// <summary>A full administrator withdrew every public share of the installation at once.</summary>
    public const string PipelineSharesRevoked = "pipeline_shares_revoked";

    /// <summary>The reading of a repository's survey data was allowed for one of its targets.</summary>
    public const string SurveyDataAllowed = "survey_data_allowed";

    /// <summary>A name, session or station a repository's survey gives was bound, ignored or reopened.</summary>
    public const string SurveyBindingChanged = "survey_binding_changed";
}

/// <summary>
/// Entity-type names of history rows that are written by hand rather than read off a mapped type's
/// CLR name — a record whose stored shape is not what the history should show.
/// </summary>
public static class AuditEntityTypes
{
    /// <summary>One section of the installation's settings; the row's id is the section's name.</summary>
    public const string AppSetting = "AppSetting";
}
