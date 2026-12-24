// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Messaging;

namespace SilexGis.Domain.Notifications;

/// <summary>
/// Which notifications must name the thing they are about, and which are excused — with the
/// reason each one is excused written down beside it.
/// </summary>
/// <remarks>
/// <para>
/// A notification that carries no target reference can never be re-checked against the reader's
/// access at the moment they read it: the only things left on the row are a name and a path the
/// producer froze when it queued, and a reader may have lost access to that object since. So a
/// row with no target is a row whose protection rule cannot be applied.
/// </para>
/// <para>
/// The target is nevertheless an optional argument rather than a required one, so that a producer
/// written elsewhere still compiles. Optional in the signature must not mean unenforced in the
/// contract, or the rule quietly rots for exactly the rows nobody audits — so the gap is held by
/// this table and the test over it instead of by the type. Every message a producer can emit is
/// either required to carry a target or named here with its reason; a new message is required by
/// default and fails that test until somebody decides which it is.
/// </para>
/// <para>
/// <b>The exemptions are meant to shrink.</b> Some are permanent — a warning that an account's own
/// password changed is about the account and has nothing to open. Others are only true today, and
/// are marked as such.
/// </para>
/// </remarks>
public static class NotificationTargetPolicy
{
    /// <summary>What marks a catalogue entry as a notification rather than a transactional message.</summary>
    public const string TemplatePrefix = "notify.";

    /// <summary>
    /// Messages allowed to carry no target, and why. Anything else in the catalogue whose key
    /// begins with <see cref="TemplatePrefix"/> must be queued with one.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Exemptions { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MessageTemplateCatalog.NotifySecurityPasswordChanged] =
                "About the account itself: there is no object with a page to open.",
            [MessageTemplateCatalog.NotifySecurityEmailChanged] =
                "About the account itself, and it is sent straight to the previous address rather "
                + "than queued at all, because the whole value of the warning is that it reaches "
                + "the mailbox that was taken away.",
            [MessageTemplateCatalog.NotifySecurityTwoFactorDisabled] =
                "About the account itself: there is no object with a page to open.",
            [MessageTemplateCatalog.NotifyGitTokenCreated] =
                "About the account itself: a token has no page to open.",
            [MessageTemplateCatalog.NotifyGitTokenRevoked] =
                "About the account itself: a token has no page to open.",
            [MessageTemplateCatalog.NotifyGitServerStale] =
                "About the installation's git server as a whole, sent to full administrators: there is no "
                + "protected row it is about. It names a time only, and links to an administrators' page.",
            [MessageTemplateCatalog.NotifyGitServerUnowned] =
                "About the installation's git server as a whole, sent to full administrators: what it is "
                + "about is on the git server, not a row here. It names a count only, and links to an "
                + "administrators' page.",
            [MessageTemplateCatalog.NotifyGitServerHeld] =
                "About the installation's git server as a whole, sent to full administrators: what it is "
                + "about is on the git server, not a row here. It names a count only, and links to an "
                + "administrators' page.",
            [MessageTemplateCatalog.NotifyJobCompleted] =
                "Temporary. A geofile import and a raster conversion name their geofile or map, but "
                + "the other kinds of job (a terrain build, an account export, a basemap extract, "
                + "a survey reading) have no protected row recorded as their subject, so the notice "
                + "for those still names nothing. The audience is unchanged: the one account that "
                + "asked for the job.",
            [MessageTemplateCatalog.NotifyJobFailed] =
                "Temporary. Same as the completion notice: targeted for a geofile import and a "
                + "raster conversion, untargeted for the kinds with no protected subject.",
            [MessageTemplateCatalog.NotifyDigest] =
                "Not queued by any producer. A daily summary is composed at send time out of the "
                + "notifications it collects, each of which carries its own target.",
            [MessageTemplateCatalog.NotifyUploadAwaitingReview] =
                "Temporary. About a held import batch, and there is no target kind for one yet: its "
                + "read rule (the uploader, or the right to read the review queue) has no home among "
                + "the protected rows a target is decided against. The message names nothing the "
                + "batch holds, and the page it links to asks the reader's rights itself.",
            [MessageTemplateCatalog.NotifyStorageStoreCap] =
                "About the installation as a whole, sent to administrators: there is no protected row "
                + "it is about. It names sizes only, and links to an administrators' page.",
            [MessageTemplateCatalog.NotifyStorageScansCap] =
                "About the installation as a whole, sent to administrators: there is no protected row "
                + "it is about. It names sizes only, and links to an administrators' page.",
            [MessageTemplateCatalog.NotifyStoragePipelineCap] =
                "About the installation as a whole, sent to administrators: the builds of every "
                + "repository together, so no one protected row it is about. It names sizes only, and "
                + "links to an administrators' page.",
            [MessageTemplateCatalog.NotifyStorageDiskLow] =
                "About the installation's own disks, sent to administrators: there is no protected row "
                + "it is about. It names a server directory and sizes, and links to an administrators' page.",
            [MessageTemplateCatalog.NotifyPipelineWebhookPaused] =
                "About an outside address, sent to the account that last changed it: an address is "
                + "a setting of the installation, not a protected row. It names the address and no "
                + "repository, and links to an administrators' page.",
            [MessageTemplateCatalog.NotifyUploadReviewed] =
                "Temporary. About the recipient's own held import batch, which has no target kind yet; "
                + "the message names nothing the batch holds.",
        };

    /// <summary>Whether a message must name what it is about.</summary>
    /// <remarks>
    /// A second wording is not a message a producer can emit, so it is not classified here. It is
    /// rendered out of the notification that owns it and carries that notification's target, and
    /// classifying it separately could only ever produce an answer contradicting the one that
    /// governs the row — a second wording of an excused message would read as required, and the
    /// contradiction would sit in the table with nothing looking at it.
    /// </remarks>
    public static bool RequiresTarget(string templateKey) =>
        templateKey.StartsWith(TemplatePrefix, StringComparison.Ordinal)
        && !MessageTemplateCatalog.IsSecondWording(templateKey)
        && !Exemptions.ContainsKey(templateKey);
}
