// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Messaging;

/// <summary>The text of one template in one language. <see cref="Subject"/> is null for SMS.</summary>
public sealed record MessageTemplateText(string? Subject, string Body);

/// <summary>
/// Everything the application knows about one kind of message: which channel carries it, which
/// placeholders it may use, and the wording shipped with the product.
/// </summary>
public sealed record MessageTemplateDefinition(
    string Key,
    MessageChannel Channel,
    string Description,
    IReadOnlyList<string> Placeholders,
    IReadOnlyDictionary<string, MessageTemplateText> Defaults)
{
    /// <summary>
    /// For a text message: the one placeholder that gives way when the message would cost more
    /// than <see cref="TextMessageFit.MaxSegments"/>. A name somebody typed, never a fact the
    /// message exists to tell. Null when nothing in the message may be shortened.
    /// </summary>
    public string? ShortenedPlaceholder { get; init; }
}

/// <summary>
/// The message vocabulary, in one place. An operator may rewrite any of these from the admin
/// settings, but may not invent new ones: a template exists only because some code path sends it.
/// </summary>
/// <remarks>
/// <para>
/// Placeholders are written <c>{name}</c> and are declared per template. Editing rejects a
/// placeholder that is not on the template's list, because an unknown one would silently render
/// as nothing — the sort of mistake only discovered when a user cannot find the code they were
/// promised. The renderer leaves declared-but-unsupplied placeholders empty for the same reason
/// it does not throw: a broken template must not stop a password reset.
/// </para>
/// <para>
/// Bodies are plain text. HTML mail would need a sanitiser, a multipart builder and a second
/// editing surface for what is, in every case here, four lines telling someone a code or a link.
/// </para>
/// </remarks>
public static class MessageTemplateCatalog
{
    /// <summary>Confirms the address an account already holds (registration, or a re-send).</summary>
    public const string EmailConfirmAddress = "email.confirm-address";

    /// <summary>Confirms a new address before it replaces the live one.</summary>
    public const string EmailChangeAddress = "email.change-address";

    public const string EmailPasswordReset = "email.password-reset";

    /// <summary>
    /// Goes to the holder of an address somebody tried to register again. Registration answers
    /// alike for a new and a taken address, so this message is where the holder learns that the
    /// account exists and how to get back into it.
    /// </summary>
    public const string EmailAlreadyRegistered = "email.already-registered";

    /// <summary>Invites somebody an administrator opened an account for to choose a password.</summary>
    public const string EmailAccountInvitation = "email.account-invitation";

    /// <summary>Second-factor code delivered by mail.</summary>
    public const string EmailTwoFactorCode = "email.two-factor-code";

    /// <summary>Second-factor code delivered by text message.</summary>
    public const string SmsTwoFactorCode = "sms.two-factor-code";

    /// <summary>Confirms a phone number before it may carry second-factor codes.</summary>
    public const string SmsVerifyPhone = "sms.verify-phone";

    // Notifications. Unlike the messages above — which answer something the recipient just did —
    // these report something that happened to them, and every one of them is governed by the
    // notification settings. Their wording deliberately names no role, kind or status word: those
    // would have to arrive as placeholders in one language and would then be untranslatable.

    public const string NotifyCavingGroupJoined = "notify.caving-group-joined";

    public const string NotifyCavingGroupRoleChanged = "notify.caving-group-role-changed";

    public const string NotifyCavingGroupRemoved = "notify.caving-group-removed";

    /// <summary>
    /// Somebody wrote to a whole caving group. The one message here whose wording is partly the
    /// sender's: everything else in this catalogue reports a fact the application already knows,
    /// and this one carries a line a person typed. It arrives in the subject rather than the body
    /// because that is the half a reader sees inside the application — the body is written for a
    /// mailbox — and a notice nobody can read where they were told about it is not a notice.
    /// </summary>
    public const string NotifyGroupAnnouncement = "notify.group-announcement";

    /// <summary>
    /// The same announcement written to be read on a phone's lock screen. A second wording of
    /// <see cref="NotifyGroupAnnouncement"/>, never queued by anything: a producer writes the
    /// message it is reporting and knows nothing about how it will travel, and whatever carries a
    /// message out of the system asks the catalogue for the wording its transport can read.
    /// </summary>
    public const string NotifyGroupAnnouncementSms = "notify.group-announcement.sms";

    public const string NotifyPermissionGranted = "notify.permission-granted";

    public const string NotifyTripParticipation = "notify.trip-participation";

    /// <summary>
    /// A trip somebody is on has been published: a link now opens a page about it that needs no
    /// account.
    /// </summary>
    /// <remarks>
    /// It names the trip and its date and points at the trip, and — like the trip-planning
    /// messages and for the same reason — no cave: where a cave is remains readable by fewer people
    /// than a trip's roster, and a message is as much an outbound copy of that as anything the API
    /// returns. It also deliberately does not say what the published page calls this reader. That
    /// answer changes — a caption can be typed a minute later, the installation's setting can be
    /// turned off — and a placeholder frozen into a queued message would go on asserting whatever
    /// was true when the link was minted. The message is the alert; the trip's own page is where
    /// the live answer is, which is why the link is the last line.
    /// </remarks>
    public const string NotifyTripPublished = "notify.trip-published";

    /// <summary>
    /// A trip was made automatically from a phone recording and needs somebody to look at it: some
    /// scans could not be settled, or the recording changed after the trip was made.
    /// </summary>
    /// <remarks>
    /// It names the recording's title and date and how many scans were left out, and never the cave
    /// or a station: who may learn where the party was is decided on the trip's page, per reader,
    /// and a message is read wherever its recipient's mail is.
    /// </remarks>
    public const string NotifyTripNeedsAttention = "notify.trip-needs-attention";

    /// <summary>
    /// A phone recording could not be made into a trip automatically and, because the installation
    /// says so, was left as a recording for somebody to make into one by hand.
    /// </summary>
    public const string NotifyTripRecordingWaiting = "notify.trip-recording-waiting";

    /// <summary>
    /// An account whose uploads are reviewed sent something, and it waits for a reviewer.
    /// </summary>
    /// <remarks>
    /// It says how many changes wait and nothing of what they are: a held change can name a cave,
    /// a place or a position nobody has decided may be written, and a message is read wherever its
    /// recipient's mail is. The upload's own page, which asks who may see what, is the link.
    /// </remarks>
    public const string NotifyUploadAwaitingReview = "notify.upload-awaiting-review";

    /// <summary>
    /// A reviewer decided about something the recipient uploaded: how many changes were accepted,
    /// turned down, or could not be written. Like the message above, it names none of them.
    /// </summary>
    public const string NotifyUploadReviewed = "notify.upload-reviewed";

    // A trip being planned. All four name the trip and its date and nothing else: the places a
    // trip is about are readable by fewer people than its roster, and a message is as much an
    // outbound copy of that as anything the API returns.

    /// <summary>Someone was asked whether they are coming on a trip being planned.</summary>
    public const string NotifyTripPlanInvitation = "notify.trip-plan-invitation";

    /// <summary>A trip somebody is on was changed while it was still being planned.</summary>
    public const string NotifyTripPlanChanged = "notify.trip-plan-changed";

    /// <summary>A trip somebody is on was called off.</summary>
    public const string NotifyTripPlanCancelled = "notify.trip-plan-cancelled";

    /// <summary>A trip somebody is on is coming up.</summary>
    /// <remarks>
    /// Sent by the pass that watches for overdue parties rather than written ahead of time onto
    /// the queue, so that a trip put back or called off stops reminding people about a date that
    /// is no longer true.
    /// </remarks>
    public const string NotifyTripPlanReminder = "notify.trip-plan-reminder";

    /// <summary>
    /// A party said when they would be back, the time has gone by, and nobody has said they are
    /// out.
    /// </summary>
    /// <remarks>
    /// It names the trip, the date and the hour that passed, and — like the four above and for the
    /// same reason — no cave. The temptation is strongest here, because an overdue party feels
    /// like the one message that ought to say where they are; but the message goes to everybody
    /// the trip names, and where a cave is remains readable by fewer people than that. Whoever
    /// runs a search reads the trip, where the answer is already kept for them.
    /// It carries no opt-out line: nobody may switch this one off, so a link that could not work
    /// would be a lie.
    /// </remarks>
    public const string NotifyTripCalloutOverdue = "notify.trip-callout-overdue";

    /// <summary>
    /// The overdue alarm written to be read on a phone with no data behind it. A second wording of
    /// <see cref="NotifyTripCalloutOverdue"/>, never queued by anything: the pass that watches the
    /// clock writes down the message, and whatever carries it out of the system asks the catalogue
    /// for the wording its transport can read.
    /// </summary>
    public const string NotifyTripCalloutOverdueSms = "notify.trip-callout-overdue.sms";

    /// <summary>
    /// Somebody asked on a trip cannot open a cave the trip is about, and the people who could
    /// change that are being told.
    /// </summary>
    /// <remarks>
    /// The one message about a trip that names a cave, and it may only be sent to somebody whose
    /// own access already opens that cave — which is what makes naming it there a reminder of
    /// something they can see rather than a disclosure of something they cannot.
    /// </remarks>
    public const string NotifyTripInviteeCannotOpenCave = "notify.trip-invitee-cannot-open-cave";

    /// <summary>A club event somebody was asked about is coming up.</summary>
    /// <remarks>
    /// <para>
    /// Sent by the same pass that reminds people about a trip, and for the same reason: a message
    /// written onto the queue when the event was arranged could not be recalled, so an evening put
    /// back or called off would still remind everybody about a date that is no longer true.
    /// </para>
    /// <para>
    /// It names the event and its date and nothing else, the way the trip messages do. An event
    /// has no cave on it to name, and the placeholder list is what keeps that true: an operator
    /// editing the wording may only use the names declared here, so one could not be written in.
    /// </para>
    /// </remarks>
    public const string NotifyEventReminder = "notify.event-reminder";

    /// <summary>Someone was asked whether they are coming to a club event.</summary>
    /// <remarks>
    /// Names the event, its date and who asked, and nothing else — the way the trip invitation
    /// does, and for the same reason. Sent to the invited person only: an invitation has no other
    /// audience.
    /// </remarks>
    public const string NotifyEventInvitation = "notify.event-invitation";

    // An expedition people are on the roster of. Like the trip messages, both name the camp and
    // who acted and nothing of what changed: the fields of a camp include the area it works in.

    /// <summary>An expedition somebody is on the roster of was changed.</summary>
    public const string NotifyExpeditionUpdate = "notify.expedition-update";

    /// <summary>An expedition somebody is on the roster of was called off.</summary>
    public const string NotifyExpeditionCancelled = "notify.expedition-cancelled";

    /// <summary>Somebody was put on the roster of an expedition.</summary>
    public const string NotifyExpeditionParticipation = "notify.expedition-participation";

    // Somebody said something where this person can hear it. Both name the document and link to
    // it, and neither carries a word of what was said: a comment body is free text a person
    // typed, and a message leaves the installation entirely — once it is in a mailbox it obeys
    // none of the rules that decided who could read it in the first place. Declaring no
    // placeholder it could arrive in is what makes that structural rather than a habit.

    /// <summary>Somebody replied to a comment this person wrote.</summary>
    public const string NotifyCommentReply = "notify.comment-reply";

    /// <summary>Somebody commented on something this person owns.</summary>
    public const string NotifyCommentOnMine = "notify.comment-on-mine";

    public const string NotifyJobCompleted = "notify.job-completed";

    public const string NotifyJobFailed = "notify.job-failed";

    /// <summary>A survey this person sent from a field device has been processed.</summary>
    public const string NotifySurveyUploadSucceeded = "notify.survey-upload-succeeded";

    /// <summary>A survey this person sent from a field device could not be processed.</summary>
    public const string NotifySurveyUploadFailed = "notify.survey-upload-failed";

    public const string NotifySecurityPasswordChanged = "notify.security-password-changed";

    /// <summary>Warns the address an account is moving away from. Sent to the old address.</summary>
    public const string NotifySecurityEmailChanged = "notify.security-email-changed";

    public const string NotifySecurityTwoFactorDisabled = "notify.security-two-factor-disabled";

    /// <summary>Tells an account holder that a git token was made for their account on the installation's git server.</summary>
    public const string NotifyGitTokenCreated = "notify.git-token-created";

    /// <summary>Tells an account holder that one of their git tokens was revoked.</summary>
    public const string NotifyGitTokenRevoked = "notify.git-token-revoked";

    /// <summary>To full administrators: access on the installation's git server has not been brought up to date for three of its intervals.</summary>
    public const string NotifyGitServerStale = "notify.git-server-stale";

    /// <summary>To full administrators: the installation's git server holds repositories SilexGIS did not make, and they were closed.</summary>
    public const string NotifyGitServerUnowned = "notify.git-server-unowned";

    /// <summary>
    /// To full administrators: hosted repositories on the git server hold data newer than the
    /// database — the two were restored from different moments — and access to them is only being
    /// taken away until an administrator releases them.
    /// </summary>
    public const string NotifyGitServerHeld = "notify.git-server-held";

    /// <summary>The daily summary. Its lines are the other messages' own subjects.</summary>
    public const string NotifyDigest = "notify.digest";

    /// <summary>To administrators: the whole file store passed a threshold of its installation cap.</summary>
    public const string NotifyStorageStoreCap = "notify.storage-store-cap";

    /// <summary>To administrators: what point clouds keep passed a threshold of their own cap.</summary>
    public const string NotifyStorageScansCap = "notify.storage-scans-cap";

    /// <summary>To administrators: the builds of all linked repositories passed a threshold of their space limit.</summary>
    public const string NotifyStoragePipelineCap = "notify.storage-pipeline-cap";

    /// <summary>To administrators: a disk the files or the processing worker write to is running short of free space.</summary>
    public const string NotifyStorageDiskLow = "notify.storage-disk-low";

    /// <summary>A build of a repository linked to a cave failed. Names the repository link and the step, never what went wrong.</summary>
    public const string NotifyPipelineRunFailed = "notify.pipeline-run-failed";

    /// <summary>
    /// The trial build of a survey the recipient joins to a linked repository's project has ended,
    /// well or not. To whoever started it alone; names the link and its cave, and nothing the trial found.
    /// </summary>
    public const string NotifyPipelineJoinTrialEnded = "notify.pipeline-join-trial-ended";

    /// <summary>
    /// A repository linked to a cave was handed to the recipient, who now owns it. Says who handed
    /// it over and what owning one means, because it takes effect without being accepted.
    /// </summary>
    public const string NotifyPipelineProjectHandedOver = "notify.pipeline-project-handed-over";

    /// <summary>
    /// A build of a repository linked to a cave was not started because the space builds may take is
    /// full. To whoever asked for it and to the full administrators; names the link, never what it holds.
    /// </summary>
    public const string NotifyPipelineRunStoreFull = "notify.pipeline-run-store-full";

    /// <summary>
    /// One linked repository's builds reached the warning percentage of its space limit, or the limit.
    /// To the link's owner and whoever may build it; names the link and sizes, never what it holds.
    /// </summary>
    public const string NotifyPipelineProjectStore = "notify.pipeline-project-store";

    /// <summary>
    /// Somebody else changed where a repository linked to a cave is fetched from, or its settings,
    /// and could not publish it themselves, so its automatic publishing — which ran in the
    /// recipient's name — was switched off. Names the link and the cave, never who or what changed.
    /// </summary>
    public const string NotifyPipelineAutoPublishSwitchedOff = "notify.pipeline-auto-publish-switched-off";

    /// <summary>
    /// Somebody else who may publish a repository linked to a cave changed where it is fetched from,
    /// or its settings, and automatic publishing now runs in their name instead of the recipient's.
    /// Names the link and the cave, never who or what changed.
    /// </summary>
    public const string NotifyPipelineAutoPublishTakenOver = "notify.pipeline-auto-publish-taken-over";

    /// <summary>
    /// The map of a cave the recipient watches was updated: a publication wrote something to it.
    /// Names the cave and nothing else — no repository, release, figure, person, or what changed.
    /// </summary>
    public const string NotifyCaveMapUpdated = "notify.cave-map-updated";

    /// <summary>
    /// An outside address that linked repositories tell about their builds stopped by itself: it
    /// failed too many times, said it is gone, or its secret can no longer be read. To the account
    /// that last changed it; names the address, and the page it links to says why.
    /// </summary>
    public const string NotifyPipelineWebhookPaused = "notify.pipeline-webhook-paused";

    /// <summary>
    /// A build of a repository linked to a cave made a release that waits to be published. To the
    /// people given Publish on the link; names the link, the cave and the release's number.
    /// </summary>
    public const string NotifyPipelineReleaseWaiting = "notify.pipeline-release-waiting";

    /// <summary>
    /// Automatic publishing of a repository linked to a cave stopped publishing its releases until
    /// somebody publishes one by hand. Names the link and the cave; the cave's page says why.
    /// </summary>
    public const string NotifyPipelinePublishPaused = "notify.pipeline-publish-paused";

    /// <summary>
    /// The 3D model a publication made the cave's could not be read. To its publisher and the
    /// people given Publish on the link; names the link, the cave and the release, and the remedy.
    /// </summary>
    public const string NotifyPipelineModelUnreadable = "notify.pipeline-model-unreadable";

    /// <summary>
    /// A publication of a repository linked to a cave failed and changed nothing. To its publisher;
    /// names the link and the cave; the publication's page says why.
    /// </summary>
    public const string NotifyPipelinePublishFailed = "notify.pipeline-publish-failed";

    /// <summary>
    /// Somebody made a public share of a repository linked to a cave, or confirmed one again over
    /// other caves or with another file, and it waits for a full administrator to open it. To the
    /// people who hold Manage on the link and to the full administrators; names the maker, the link
    /// and the cave. Never the share's address.
    /// </summary>
    public const string NotifyPipelineShareMade = "notify.pipeline-share-made";

    /// <summary>
    /// A publication changed a file of an open public share of a repository linked to a cave: the file
    /// is public already, and no full administrator has looked at it. To the full administrators; names
    /// the link and the cave. Never the share's address.
    /// </summary>
    public const string NotifyPipelineSharePublished = "notify.pipeline-share-published";

    /// <summary>Languages every template ships in. A locale outside this set falls back to English.</summary>
    public static IReadOnlyList<string> Locales { get; } = ["en", "ro"];

    public const string FallbackLocale = "en";

    /// <summary>Placeholder every template may use: the installation's name.</summary>
    private const string AppName = "appName";

    /// <summary>Placeholder every template may use: how the recipient is addressed.</summary>
    private const string DisplayName = "displayName";

    /// <summary>Notification placeholder: whoever did the thing being reported.</summary>
    private const string ActorName = "actorName";

    /// <summary>Notification placeholder: where the installation lives, for a "go and look" link.</summary>
    /// <remarks>
    /// A template that links to one particular thing does not need this: the sender resolves that
    /// message's own "url" against the installation's address before rendering, so writing the two
    /// side by side would produce the address twice.
    /// </remarks>
    private const string SiteUrl = "siteUrl";

    /// <summary>
    /// Notification placeholder: the one-click opt-out line. Filled by the worker, which is the
    /// only thing that knows the recipient and can sign a token for them.
    /// </summary>
    private const string UnsubscribeUrl = "unsubscribeUrl";

    public static IReadOnlyList<MessageTemplateDefinition> All { get; } =
    [
        new(
            EmailConfirmAddress,
            MessageChannel.Email,
            "Sent when an account's own address needs confirming — after registration, or on request.",
            [AppName, DisplayName, "url", "expiresHours"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Confirm your {appName} address",
                    """
                    Hello {displayName},

                    Confirm this address to finish setting up your {appName} account:

                    {url}

                    The link is valid for {expiresHours} hours. If you did not create this account,
                    ignore this message — nothing further will happen.
                    """),
                ["ro"] = new(
                    "Confirmă-ți adresa {appName}",
                    """
                    Bună ziua {displayName},

                    Confirmă această adresă pentru a finaliza configurarea contului {appName}:

                    {url}

                    Linkul este valabil {expiresHours} ore. Dacă nu tu ai creat acest cont,
                    ignoră acest mesaj — nu se va întâmpla nimic.
                    """),
            }),

        new(
            EmailChangeAddress,
            MessageChannel.Email,
            "Sent to the proposed new address when someone changes the address on their account.",
            [AppName, DisplayName, "url", "expiresHours"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Confirm your new {appName} address",
                    """
                    Hello {displayName},

                    Confirm this address to make it the one on your {appName} account:

                    {url}

                    The link is valid for {expiresHours} hours. Until then your current address is
                    unchanged. If you did not ask for this, ignore this message — nothing has changed.
                    """),
                ["ro"] = new(
                    "Confirmă noua adresă {appName}",
                    """
                    Bună ziua {displayName},

                    Confirmă această adresă pentru a deveni adresa contului tău {appName}:

                    {url}

                    Linkul este valabil {expiresHours} ore. Până atunci adresa actuală rămâne neschimbată.
                    Dacă nu tu ai cerut acest lucru, ignoră mesajul — nimic nu s-a schimbat.
                    """),
            }),

        new(
            EmailPasswordReset,
            MessageChannel.Email,
            "Sent when someone asks to reset a forgotten password.",
            [AppName, DisplayName, "url", "expiresHours"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Reset your {appName} password",
                    """
                    Hello {displayName},

                    Open this link to choose a new password:

                    {url}

                    The link is valid for {expiresHours} hours and can be used once. If you did not
                    ask for a reset, ignore this message — your password stays as it is.
                    """),
                ["ro"] = new(
                    "Resetează parola {appName}",
                    """
                    Bună ziua {displayName},

                    Deschide acest link pentru a alege o parolă nouă:

                    {url}

                    Linkul este valabil {expiresHours} ore și poate fi folosit o singură dată. Dacă nu
                    tu ai cerut resetarea, ignoră mesajul — parola rămâne neschimbată.
                    """),
            }),

        new(
            EmailAlreadyRegistered,
            MessageChannel.Email,
            "Sent to the holder of an address when somebody tries to register it again.",
            [AppName, DisplayName, "url", "expiresHours"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You already have a {appName} account",
                    """
                    Hello {displayName},

                    Somebody, perhaps you, asked to open a new {appName} account with this address.
                    This address already has an account, so no second one was opened.

                    To get in, sign in with this address as usual. If you do not remember your
                    password, open this link to choose a new one:

                    {url}

                    The link is valid for {expiresHours} hours and can be used once. If you did not
                    ask for anything, ignore this message — your account stays as it is.
                    """),
                ["ro"] = new(
                    "Ai deja un cont {appName}",
                    """
                    Bună ziua {displayName},

                    Cineva, poate chiar tu, a cerut deschiderea unui cont {appName} nou cu această
                    adresă. Adresa are deja un cont, așa că nu a fost deschis un al doilea.

                    Ca să intri, autentifică-te cu această adresă ca de obicei. Dacă nu îți amintești
                    parola, deschide acest link pentru a alege una nouă:

                    {url}

                    Linkul este valabil {expiresHours} ore și poate fi folosit o singură dată. Dacă nu
                    ai cerut nimic, ignoră mesajul — contul rămâne neschimbat.
                    """),
            }),

        new(
            EmailAccountInvitation,
            MessageChannel.Email,
            "Sent when an administrator opens an account for somebody, so they can choose a password.",
            [AppName, DisplayName, "email", "url", "expiresHours"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your {appName} account is ready",
                    """
                    Hello {displayName},

                    An account has been opened for you on {appName}. You sign in with this address:
                    {email}

                    Open this link to choose your password:

                    {url}

                    The link is valid for {expiresHours} hours and can be used once. If it runs out,
                    ask whoever runs {appName} to send you a new one.
                    """),
                ["ro"] = new(
                    "Contul tău {appName} este pregătit",
                    """
                    Bună ziua {displayName},

                    Ți-a fost deschis un cont în {appName}. Te autentifici cu această adresă:
                    {email}

                    Deschide acest link pentru a-ți alege parola:

                    {url}

                    Linkul este valabil {expiresHours} ore și poate fi folosit o singură dată. Dacă expiră,
                    cere-le celor care administrează {appName} să-ți trimită unul nou.
                    """),
            }),

        new(
            EmailTwoFactorCode,
            MessageChannel.Email,
            "Carries a sign-in code to someone whose second factor is their email address.",
            [AppName, DisplayName, "code", "expiresMinutes"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{code} is your {appName} sign-in code",
                    """
                    Hello {displayName},

                    Your sign-in code is {code}. It expires in {expiresMinutes} minutes.

                    If you are not signing in right now, someone else knows your password — change it
                    as soon as you can.
                    """),
                ["ro"] = new(
                    "{code} este codul tău de autentificare {appName}",
                    """
                    Bună ziua {displayName},

                    Codul de autentificare este {code}. Expiră în {expiresMinutes} minute.

                    Dacă nu te autentifici chiar acum, altcineva îți cunoaște parola — schimb-o
                    cât mai curând.
                    """),
            }),

        new(
            SmsTwoFactorCode,
            MessageChannel.Sms,
            "Carries a sign-in code to someone whose second factor is their phone.",
            [AppName, "code", "expiresMinutes"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(null, "{code} is your {appName} sign-in code. It expires in {expiresMinutes} minutes."),
                ["ro"] = new(null, "{code} este codul tău de autentificare {appName}. Expiră în {expiresMinutes} minute."),
            }),

        new(
            SmsVerifyPhone,
            MessageChannel.Sms,
            "Confirms a phone number before it is allowed to carry sign-in codes.",
            [AppName, "code", "expiresMinutes"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(null, "{code} is your {appName} phone verification code. It expires in {expiresMinutes} minutes."),
                ["ro"] = new(null, "{code} este codul tău de verificare a telefonului {appName}. Expiră în {expiresMinutes} minute."),
            }),

        new(
            NotifyCavingGroupJoined,
            MessageChannel.Email,
            "Someone was added to a caving group.",
            [AppName, DisplayName, ActorName, "cavingGroupName", SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were added to {cavingGroupName}",
                    """
                    Hello {displayName},

                    {actorName} added you to the caving group {cavingGroupName} on {appName}.

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost adăugat în {cavingGroupName}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a adăugat în grupul {cavingGroupName} pe {appName}.

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyCavingGroupRoleChanged,
            MessageChannel.Email,
            "Someone's role within a caving group was changed.",
            [AppName, DisplayName, ActorName, "cavingGroupName", SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your role in {cavingGroupName} changed",
                    """
                    Hello {displayName},

                    {actorName} changed your role in the caving group {cavingGroupName}. You can see what you can
                    now do from the caving group's page:

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Rolul tău în {cavingGroupName} s-a schimbat",
                    """
                    Bună ziua {displayName},

                    {actorName} ți-a schimbat rolul în grupul {cavingGroupName}. Poți vedea ce poți face
                    acum din pagina grupului:

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyCavingGroupRemoved,
            MessageChannel.Email,
            "Someone was removed from a caving group.",
            [AppName, DisplayName, ActorName, "cavingGroupName", SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were removed from {cavingGroupName}",
                    """
                    Hello {displayName},

                    {actorName} removed you from the caving group {cavingGroupName} on {appName}. You may no longer
                    have access to what that caving group could see.

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost eliminat din {cavingGroupName}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a eliminat din grupul {cavingGroupName} pe {appName}. Este posibil să nu
                    mai ai acces la ce mai vedea acel grup.

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyGroupAnnouncement,
            MessageChannel.Email,
            "Someone with the right to do so wrote to everybody on a caving group's roster.",
            [AppName, DisplayName, ActorName, "cavingGroupName", "announcement", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{actorName} wrote to {cavingGroupName}: {announcement}",
                    """
                    Hello {displayName},

                    {actorName} wrote to the caving group {cavingGroupName}:

                    {announcement}

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{actorName} a scris grupului {cavingGroupName}: {announcement}",
                    """
                    Bună ziua {displayName},

                    {actorName} a scris grupului {cavingGroupName}:

                    {announcement}

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Deliberately says less than the message it is a wording of, and the narrowing is the
        // point rather than an economy. A text leaves the installation and obeys none of its rules
        // afterwards — it does not expire, it cannot be withdrawn, and nothing re-checks the
        // reader's access at the moment they look at it — so this says that an announcement
        // arrived and where to read it, and resolves none of it into the message itself. Three
        // things the mailbox wording carries are therefore absent: the announcement, which is a
        // line somebody typed for a roster and is exactly what a reader who has since left the
        // club must stop seeing; the greeting, because a phone already knows whose it is and every
        // character is billed; and the one-click opt-out, because it is a signed link that would
        // travel unrecallably beside the notice it opts out of, and this channel is switched off
        // in the same settings that switched it on.
        new(
            NotifyGroupAnnouncementSms,
            MessageChannel.Sms,
            "The same announcement, written for a phone: that one arrived, and where to read it.",
            [AppName, ActorName, "cavingGroupName", "url"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(null, "{appName}: {actorName} wrote to {cavingGroupName}. Read it at {url}"),
                ["ro"] = new(null, "{appName}: {actorName} a scris grupului {cavingGroupName}. Citește mesajul la {url}"),
            }),

        new(
            NotifyPermissionGranted,
            MessageChannel.Email,
            "Someone was given access to a record — directly, or through a caving group they belong to.",
            [AppName, DisplayName, ActorName, "objectName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were given access to {objectName}",
                    """
                    Hello {displayName},

                    {actorName} gave you access to {objectName} on {appName}:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai primit acces la {objectName}",
                    """
                    Bună ziua {displayName},

                    {actorName} ți-a dat acces la {objectName} pe {appName}:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripParticipation,
            MessageChannel.Email,
            "Someone was listed as taking part in a trip.",
            [AppName, DisplayName, ActorName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were listed on the trip {tripTitle}",
                    """
                    Hello {displayName},

                    {actorName} listed you as taking part in {tripTitle} on {tripDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost trecut în tura {tripTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a trecut ca participant la {tripTitle} în data de {tripDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripPublished,
            MessageChannel.Email,
            "A trip someone is on was published as a page anybody with the link can read.",
            [AppName, DisplayName, ActorName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The trip {tripTitle} has been published",
                    """
                    Hello {displayName},

                    {actorName} published the trip {tripTitle} of {tripDate} on {appName}. Anyone
                    holding the link can now open a page showing who was on the trip, what the page
                    calls each of them, and where each was last reported — without an account.

                    Open the trip to see what the page calls you, and until when the link works:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Tura {tripTitle} a fost publicată",
                    """
                    Bună ziua {displayName},

                    {actorName} a publicat tura {tripTitle} din {tripDate} pe {appName}. Oricine are
                    linkul poate deschide acum o pagină care arată cine a fost în tură, cum îi
                    numește pagina pe fiecare și unde a fost raportat ultima dată fiecare — fără cont.

                    Deschide tura pentru a vedea cum te numește pagina și până când funcționează
                    linkul:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripNeedsAttention,
            MessageChannel.Email,
            "A trip made automatically from a phone recording needs somebody to look at it.",
            [AppName, DisplayName, "tripTitle", "tripDate", "unsettledCount", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The trip {tripTitle} needs attention",
                    """
                    Hello {displayName},

                    The trip {tripTitle} of {tripDate} was made on {appName} from a recording a phone
                    sent. Not everything in the recording could be settled automatically: {unsettledCount}
                    scans were left out of the trip, or the recording changed after the trip was made.

                    Open the trip to see what needs looking at, and clear the flag once it is done:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Tura {tripTitle} are nevoie de atenție",
                    """
                    Bună ziua {displayName},

                    Tura {tripTitle} din {tripDate} a fost creată pe {appName} dintr-o înregistrare
                    trimisă de un telefon. Nu tot ce conține înregistrarea a putut fi stabilit automat:
                    {unsettledCount} scanări au rămas în afara turei, sau înregistrarea s-a schimbat
                    după ce tura a fost creată.

                    Deschide tura pentru a vedea ce trebuie verificat și scoate marcajul când ai terminat:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripRecordingWaiting,
            MessageChannel.Email,
            "A phone recording could not be made into a trip automatically and waits as a recording.",
            [AppName, DisplayName, "tripTitle", "tripDate", "unsettledCount", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The recording {tripTitle} was not made into a trip",
                    """
                    Hello {displayName},

                    A phone sent the recording {tripTitle} of {tripDate} to {appName}. {unsettledCount}
                    of its scans could not be settled automatically, and this installation makes a
                    trip from a recording only when everything in it can be. The recording is kept
                    and waits for somebody to make it into a trip by hand.

                    The cave it was recorded in:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Înregistrarea {tripTitle} nu a devenit tură",
                    """
                    Bună ziua {displayName},

                    Un telefon a trimis înregistrarea {tripTitle} din {tripDate} pe {appName}.
                    {unsettledCount} dintre scanările ei nu au putut fi stabilite automat, iar această
                    instalare face o tură dintr-o înregistrare numai când totul în ea poate fi stabilit.
                    Înregistrarea este păstrată și așteaptă să fie transformată în tură de mână.

                    Peștera în care a fost înregistrată:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyUploadAwaitingReview,
            MessageChannel.Email,
            "An account whose uploads are reviewed sent something that waits for a reviewer.",
            [AppName, DisplayName, "lineCount", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "An upload waits for review",
                    """
                    Hello {displayName},

                    An account whose uploads are reviewed on {appName} sent {lineCount} changes.
                    Nothing of them is written until a reviewer decides.

                    Open the upload to review it:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "O încărcare așteaptă verificarea",
                    """
                    Bună ziua {displayName},

                    Un cont ale cărui încărcări sunt verificate pe {appName} a trimis {lineCount}
                    modificări. Nimic din ele nu este scris până când nu decide un verificator.

                    Deschide încărcarea pentru a o verifica:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyUploadReviewed,
            MessageChannel.Email,
            "A reviewer decided about changes the recipient uploaded while under review.",
            [AppName, DisplayName, "acceptedCount", "rejectedCount", "failedCount", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your upload was reviewed",
                    """
                    Hello {displayName},

                    A reviewer on {appName} decided about changes you uploaded: {acceptedCount} accepted,
                    {rejectedCount} turned down, {failedCount} accepted but could not be written.

                    See what was decided, and any note the reviewer left:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Încărcarea ta a fost verificată",
                    """
                    Bună ziua {displayName},

                    Un verificator de pe {appName} a decis asupra modificărilor încărcate de tine:
                    {acceptedCount} acceptate, {rejectedCount} respinse, {failedCount} acceptate, dar
                    care nu au putut fi scrise.

                    Vezi ce s-a decis și nota lăsată de verificator, dacă există:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripPlanInvitation,
            MessageChannel.Email,
            "Someone was asked whether they are coming on a trip being planned.",
            [AppName, DisplayName, ActorName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were invited to {tripTitle}",
                    """
                    Hello {displayName},

                    {actorName} invited you to {tripTitle} on {tripDate}. You can answer here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost invitat la {tripTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a invitat la {tripTitle} în data de {tripDate}. Poți răspunde aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripPlanChanged,
            MessageChannel.Email,
            "A trip someone is on was changed while it was still being planned.",
            [AppName, DisplayName, ActorName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{tripTitle} has changed",
                    """
                    Hello {displayName},

                    {actorName} changed {tripTitle}, planned for {tripDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "S-a modificat {tripTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} a modificat {tripTitle}, planificată pentru {tripDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripPlanCancelled,
            MessageChannel.Email,
            "A trip someone is on was called off.",
            [AppName, DisplayName, ActorName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{tripTitle} was called off",
                    """
                    Hello {displayName},

                    {actorName} called off {tripTitle}, planned for {tripDate}. It is not going ahead.

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{tripTitle} a fost anulată",
                    """
                    Bună ziua {displayName},

                    {actorName} a anulat {tripTitle}, planificată pentru {tripDate}. Tura nu mai are loc.

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripPlanReminder,
            MessageChannel.Email,
            "A trip someone is on is coming up.",
            [AppName, DisplayName, "tripTitle", "tripDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{tripTitle} is coming up",
                    """
                    Hello {displayName},

                    {tripTitle} is on {tripDate}. What has been arranged for it is here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Se apropie {tripTitle}",
                    """
                    Bună ziua {displayName},

                    {tripTitle} are loc în data de {tripDate}. Ce s-a stabilit pentru ea găsești aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyTripCalloutOverdue,
            MessageChannel.Email,
            "A party is past the time they said they would be back, and nobody has stood the alarm down.",
            [AppName, DisplayName, "tripTitle", "tripDate", "expectedReturn", "url"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{tripTitle} is overdue",
                    """
                    Hello {displayName},

                    {tripTitle} on {tripDate} was due back by {expectedReturn}, and nobody has said
                    it is out. You are being told because the trip names you.

                    If you know the party is safe, say so here — anyone the trip names can:

                    {url}

                    If nobody can reach them, the trip records what was arranged for this.
                    """),
                ["ro"] = new(
                    "{tripTitle} a depășit ora de întoarcere",
                    """
                    Bună ziua {displayName},

                    {tripTitle} din data de {tripDate} trebuia să se încheie până la
                    {expectedReturn}, iar nimeni nu a confirmat că echipa a ieșit. Primești acest
                    mesaj pentru că tura te numește.

                    Dacă știi că echipa este în siguranță, confirmă aici — o poate face oricine
                    este numit pe tură:

                    {url}

                    Dacă nimeni nu îi poate contacta, tura consemnează ce s-a stabilit pentru acest caz.
                    """),
            }),

        // Written as its own text rather than as the mailbox wording shortened, because it is the
        // one message here that has to work for somebody standing at a car park entrance with no
        // data: what is legible before anything is opened is part of the safety argument, so the
        // message leads with which party and what is wrong and puts the link last. Three things
        // the mailbox wording carries are absent. The greeting, because a phone already knows
        // whose it is and every character is billed. The date on its own, because the hour that
        // passed already contains it. And the installation's name in front, because the ten
        // characters it costs are worth more spent on the alarm, and the address inside the link
        // says where this came from.
        //
        // The Romanian was written first and the English follows it, which is the only order that
        // works: a text is carried in seven-bit form only while every character is in that
        // alphabet, and Romanian's diacritics are not, so the whole Romanian message is carried
        // two bytes to the character and fits 67 of them in a part-message where English fits 153.
        // Fitting the half-capacity language first means both fit; the other way round, the second
        // language quietly becomes the one that costs double.
        new(
            NotifyTripCalloutOverdueSms,
            MessageChannel.Sms,
            "The same overdue alarm, written for a phone: which party, what has not been confirmed, and by when.",
            ["tripTitle", "expectedReturn", "url"],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(null, "{tripTitle}: nobody has confirmed the party is out. Due back {expectedReturn} {url}"),
                ["ro"] = new(null, "{tripTitle}: ieșire neconfirmată. Termen {expectedReturn} {url}"),
            })
        {
            // A title is as long as somebody made it. The hour and the link are what a reader acts
            // on, so it is the title that is cut when the three do not fit.
            ShortenedPlaceholder = "tripTitle",
        },

        new(
            NotifyTripInviteeCannotOpenCave,
            MessageChannel.Email,
            "Someone asked on a trip cannot open a cave the trip is about.",
            [AppName, DisplayName, ActorName, "inviteeName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{inviteeName} cannot open {caveName}",
                    """
                    Hello {displayName},

                    {actorName} asked {inviteeName} on a trip to {caveName}, which {inviteeName} has
                    no access to. Being asked on a trip grants none: only somebody who may change
                    that cave's permissions can. The link below opens them with read access for
                    {inviteeName} already proposed; nothing is granted until you confirm it there.

                    {url}

                    This message goes to the cave's owner and to full administrators, and to nobody
                    else — somebody who may grant access to it in another way, through a club for
                    instance, has not been told. Please pass it on if it is not yours to act on.

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{inviteeName} nu are acces la {caveName}",
                    """
                    Bună ziua {displayName},

                    {actorName} a invitat pe {inviteeName} la o tură în {caveName}, la care
                    {inviteeName} nu are acces. Invitația la o tură nu acordă acces: numai cineva
                    care poate schimba permisiunile peșterii poate face asta. Legătura de mai jos
                    le deschide cu accesul de citire pentru {inviteeName} deja propus; nimic nu se
                    acordă până nu confirmi acolo.

                    {url}

                    Acest mesaj ajunge la proprietarul peșterii și la administratorii deplini, și la
                    nimeni altcineva — cineva care poate acorda acces altfel, printr-un club de
                    exemplu, nu a fost înștiințat. Transmite-l mai departe dacă nu ține de tine.

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyEventReminder,
            MessageChannel.Email,
            "A club event someone was asked about is coming up.",
            [AppName, DisplayName, "eventTitle", "eventDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{eventTitle} is coming up",
                    """
                    Hello {displayName},

                    {eventTitle} is on {eventDate}. What has been arranged for it is here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Se apropie {eventTitle}",
                    """
                    Bună ziua {displayName},

                    {eventTitle} are loc în data de {eventDate}. Ce s-a stabilit pentru el găsești aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyEventInvitation,
            MessageChannel.Email,
            "Someone was asked whether they are coming to a club event.",
            [AppName, DisplayName, ActorName, "eventTitle", "eventDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were invited to {eventTitle}",
                    """
                    Hello {displayName},

                    {actorName} invited you to {eventTitle} on {eventDate}. You can answer here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost invitat la {eventTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a invitat la {eventTitle} în data de {eventDate}. Poți răspunde aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyExpeditionUpdate,
            MessageChannel.Email,
            "An expedition someone is on the roster of was changed.",
            [AppName, DisplayName, ActorName, "expeditionName", "expeditionDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{expeditionName} was changed",
                    """
                    Hello {displayName},

                    {actorName} changed {expeditionName}, which starts on {expeditionDate}. What it says now is here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{expeditionName} a fost modificată",
                    """
                    Bună ziua {displayName},

                    {actorName} a modificat {expeditionName}, care începe în data de {expeditionDate}. Ce scrie acum găsești aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyExpeditionCancelled,
            MessageChannel.Email,
            "An expedition someone is on the roster of was called off.",
            [AppName, DisplayName, ActorName, "expeditionName", "expeditionDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{expeditionName} was called off",
                    """
                    Hello {displayName},

                    {actorName} called off {expeditionName}, which was due to start on {expeditionDate}. Its page is here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{expeditionName} a fost anulată",
                    """
                    Bună ziua {displayName},

                    {actorName} a anulat {expeditionName}, care urma să înceapă în data de {expeditionDate}. Pagina ei este aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyExpeditionParticipation,
            MessageChannel.Email,
            "Someone was put on the roster of an expedition.",
            [AppName, DisplayName, ActorName, "expeditionName", "expeditionDate", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You were put on the roster of {expeditionName}",
                    """
                    Hello {displayName},

                    {actorName} put you on the roster of {expeditionName}, which starts on {expeditionDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Ai fost trecut pe lista expediției {expeditionName}",
                    """
                    Bună ziua {displayName},

                    {actorName} te-a trecut pe lista expediției {expeditionName}, care începe în data de {expeditionDate}:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyCommentReply,
            MessageChannel.Email,
            "Someone replied to a comment this person wrote.",
            [AppName, DisplayName, ActorName, "documentTitle", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{actorName} replied to your comment on {documentTitle}",
                    """
                    Hello {displayName},

                    {actorName} replied to your comment on {documentTitle}. You can read it here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{actorName} a răspuns la comentariul tău de la {documentTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} a răspuns la comentariul tău de la {documentTitle}. Îl
                    poți citi aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyCommentOnMine,
            MessageChannel.Email,
            "Someone commented on something this person owns.",
            [AppName, DisplayName, ActorName, "documentTitle", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{actorName} commented on {documentTitle}",
                    """
                    Hello {displayName},

                    {actorName} left a comment on {documentTitle}, which is yours. You can read it
                    here:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{actorName} a comentat la {documentTitle}",
                    """
                    Bună ziua {displayName},

                    {actorName} a lăsat un comentariu la {documentTitle}, care îți aparține. Îl
                    poți citi aici:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyStorageStoreCap,
            MessageChannel.Email,
            "To administrators: the file store passed the notice or warning percentage of the installation's cap.",
            [AppName, DisplayName, "used", "cap", "percent", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{appName} storage is {percent}% full",
                    """
                    Hello {displayName},

                    The files kept on {appName} take {used} of the {cap} the installation may hold
                    ({percent}%). When the cap is reached, uploads and processing runs are refused.

                    The storage report shows what fills the store and what could be deleted:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Spațiul de stocare {appName} este plin în proporție de {percent}%",
                    """
                    Bună ziua {displayName},

                    Fișierele păstrate pe {appName} ocupă {used} din cei {cap} pe care îi poate
                    păstra instalarea ({percent}%). Când limita este atinsă, încărcările și
                    prelucrările sunt refuzate.

                    Raportul de stocare arată ce ocupă spațiul și ce s-ar putea șterge:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyStorageScansCap,
            MessageChannel.Email,
            "To administrators: what point clouds keep passed the notice or warning percentage of their own cap.",
            [AppName, DisplayName, "used", "cap", "percent", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{appName} point clouds use {percent}% of their storage",
                    """
                    Hello {displayName},

                    Point clouds on {appName} — the uploaded originals and everything made from
                    them — take {used} of the {cap} set aside for them ({percent}%). When that is
                    reached, point-cloud uploads and processing runs are refused.

                    The storage report shows what fills the store and what could be deleted:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Norii de puncte {appName} ocupă {percent}% din spațiul lor",
                    """
                    Bună ziua {displayName},

                    Norii de puncte de pe {appName} — originalele încărcate și tot ce s-a făcut din
                    ele — ocupă {used} din cei {cap} rezervați pentru ei ({percent}%). Când limita
                    este atinsă, încărcările și prelucrările de nori de puncte sunt refuzate.

                    Raportul de stocare arată ce ocupă spațiul și ce s-ar putea șterge:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyStoragePipelineCap,
            MessageChannel.Email,
            "To administrators: the builds of all linked repositories passed the notice or warning percentage of their space limit, or reached it.",
            [AppName, DisplayName, "used", "cap", "percent", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{appName} repository builds use {percent}% of their space",
                    """
                    Hello {displayName},

                    Repository builds on {appName} use {used} of {cap} ({percent}%). Older
                    builds will be removed automatically; builds may be refused when full. The
                    limit is set on the settings page, under Repository builds.

                    The storage report shows what fills the store and what could be deleted:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Construirile din depozite {appName} ocupă {percent}% din spațiul lor",
                    """
                    Bună ziua {displayName},

                    Construirile din depozite de pe {appName} ocupă {used} din {cap} ({percent}%).
                    Construirile mai vechi vor fi șterse automat; când spațiul este plin, construirile
                    pot fi refuzate. Limita se stabilește în pagina de setări, la Construiri din
                    depozite.

                    Raportul de stocare arată ce ocupă spațiul și ce s-ar putea șterge:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyStorageDiskLow,
            MessageChannel.Email,
            "To administrators: a disk the files or the processing worker write to is running short of free space.",
            [AppName, DisplayName, "directory", "free", "minFree", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{appName} is running short of disk space",
                    """
                    Hello {displayName},

                    The disk holding {directory} on {appName} has {free} free. The installation is
                    set to keep at least {minFree} free, about what the next two large processing
                    runs need. When the disk is full, uploads and processing runs are refused.

                    The storage report shows what fills the store and what could be deleted:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "{appName} rămâne fără spațiu pe disc",
                    """
                    Bună ziua {displayName},

                    Discul pe care se află {directory} pe {appName} mai are {free} liberi. Instalarea
                    este setată să păstreze liberi cel puțin {minFree}, cam cât au nevoie următoarele
                    două prelucrări mari. Când discul este plin, încărcările și prelucrările sunt
                    refuzate.

                    Raportul de stocare arată ce ocupă spațiul și ce s-ar putea șterge:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyJobCompleted,
            MessageChannel.Email,
            "A background task someone started finished successfully.",
            [AppName, DisplayName, SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your {appName} upload has finished processing",
                    """
                    Hello {displayName},

                    A task you started has finished processing and the result is ready:

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Sarcina ta {appName} s-a încheiat",
                    """
                    Bună ziua {displayName},

                    O sarcină pe care ai pornit-o s-a încheiat, iar rezultatul este gata:

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyJobFailed,
            MessageChannel.Email,
            "A background task someone started could not be completed.",
            [AppName, DisplayName, "error", SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your {appName} upload could not be processed",
                    """
                    Hello {displayName},

                    A task you started could not be completed:

                    {error}

                    You can try again from {siteUrl} — if it keeps failing, tell an administrator.

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Sarcina ta {appName} nu a putut fi finalizată",
                    """
                    Bună ziua {displayName},

                    O sarcină pe care ai pornit-o nu a putut fi finalizată:

                    {error}

                    Poți încerca din nou de la {siteUrl} — dacă eșuează în continuare, anunță un
                    administrator.

                    {unsubscribeUrl}
                    """),
            }),

        // A survey sent from a field device names its survey and its cave and links to the page
        // the run is watched on. It declares no placeholder a position, a station name, the party
        // or the compiler's words could arrive in: the run's messages and log quote all of them,
        // and they are the cave's to show, on that page, to whoever may still read it there.
        new(
            NotifySurveyUploadSucceeded,
            MessageChannel.Email,
            "A survey someone sent from a field device has been processed.",
            [AppName, DisplayName, "surveyTitle", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your survey {surveyTitle} has been processed",
                    """
                    Hello {displayName},

                    The survey {surveyTitle} you sent to {appName} for the cave {caveName} has been
                    processed. What it produced is listed on its page:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Topografia ta {surveyTitle} a fost procesată",
                    """
                    Bună ziua {displayName},

                    Topografia {surveyTitle} pe care ai trimis-o pe {appName} pentru peștera
                    {caveName} a fost procesată. Ce a rezultat este pe pagina ei:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifySurveyUploadFailed,
            MessageChannel.Email,
            "A survey someone sent from a field device could not be processed.",
            [AppName, DisplayName, "surveyTitle", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your survey {surveyTitle} could not be processed",
                    """
                    Hello {displayName},

                    The survey {surveyTitle} you sent to {appName} for the cave {caveName} could not
                    be processed. Its files are kept; its page says what went wrong, and it can be run
                    again from there:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Topografia ta {surveyTitle} nu a putut fi procesată",
                    """
                    Bună ziua {displayName},

                    Topografia {surveyTitle} pe care ai trimis-o pe {appName} pentru peștera
                    {caveName} nu a putut fi procesată. Fișierele ei sunt păstrate; pagina ei spune
                    ce nu a mers și de acolo poate fi rulată din nou:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // The three security alerts carry no unsubscribe link: the settings page refuses to switch
        // this category off, so offering a link that cannot work would be a lie.
        new(
            NotifySecurityPasswordChanged,
            MessageChannel.Email,
            "Warns an account holder that the password on their account was changed.",
            [AppName, DisplayName, SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The password on your {appName} account was changed",
                    """
                    Hello {displayName},

                    The password on your {appName} account has just been changed.

                    If that was you, nothing more is needed. If it was not, someone else has access
                    to your account — reset your password immediately and tell an administrator:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Parola contului tău {appName} a fost schimbată",
                    """
                    Bună ziua {displayName},

                    Parola contului tău {appName} tocmai a fost schimbată.

                    Dacă tu ai făcut acest lucru, nu mai este nimic de făcut. Dacă nu,
                    altcineva are acces la contul tău — resetează parola imediat și anunță
                    un administrator:

                    {siteUrl}
                    """),
            }),

        new(
            NotifySecurityEmailChanged,
            MessageChannel.Email,
            "Warns the address an account is moving away from. Sent to the old address, not the new one.",
            [AppName, DisplayName, "newEmail", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The address on your {appName} account was changed",
                    """
                    Hello {displayName},

                    The address on your {appName} account has been changed to {newEmail}. This
                    message is the last one this address will receive.

                    If that was not you, someone else has access to your account — tell an
                    administrator now, because you can no longer reset the password yourself:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Adresa contului tău {appName} a fost schimbată",
                    """
                    Bună ziua {displayName},

                    Adresa contului tău {appName} a fost schimbată în {newEmail}. Acesta
                    este ultimul mesaj primit la această adresă.

                    Dacă nu tu ai făcut acest lucru, altcineva are acces la contul
                    tău — anunță imediat un administrator, deoarece nu mai poți reseta
                    singur parola:

                    {siteUrl}
                    """),
            }),

        new(
            NotifySecurityTwoFactorDisabled,
            MessageChannel.Email,
            "Warns an account holder that two-factor sign-in was switched off on their account.",
            [AppName, DisplayName, SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Two-factor sign-in was switched off on your {appName} account",
                    """
                    Hello {displayName},

                    Two-factor sign-in has been switched off on your {appName} account. Your password
                    is now the only thing protecting it.

                    If that was not you, switch it back on and change your password:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Autentificarea în doi pași a fost dezactivată pe contul {appName}",
                    """
                    Bună ziua {displayName},

                    Autentificarea în doi pași a fost dezactivată pe contul tău {appName}.
                    Parola este acum singurul lucru care îl protejează.

                    Dacă nu tu ai făcut acest lucru, reactiveaz-o și schimbă-ți parola:

                    {siteUrl}
                    """),
            }),

        // A git token is a credential of the same weight as a password for whoever holds it: the
        // holder is told of each one made and each one revoked, by name, and by nothing else.
        new(
            NotifyGitTokenCreated,
            MessageChannel.Email,
            "Tells an account holder that a git token was made for their account on the installation's git server.",
            [AppName, DisplayName, "tokenName", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "A git token was made for your {appName} account",
                    """
                    Hello {displayName},

                    A git token named {tokenName} was made for your account.

                    If that was not you, revoke it on your account's git access page and change your
                    password:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "A fost creat un token git pentru contul tău {appName}",
                    """
                    Bună ziua {displayName},

                    A fost creat un token git numit {tokenName} pentru contul tău.

                    Dacă nu tu ai făcut acest lucru, revocă-l din pagina de acces git a
                    contului tău și schimbă-ți parola:

                    {siteUrl}
                    """),
            }),

        new(
            NotifyGitTokenRevoked,
            MessageChannel.Email,
            "Tells an account holder that one of their git tokens was revoked.",
            [AppName, DisplayName, "tokenName", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "A git token of your {appName} account was revoked",
                    """
                    Hello {displayName},

                    The git token named {tokenName} was revoked. A git client that still uses it is
                    refused from now on.

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Un token git al contului tău {appName} a fost revocat",
                    """
                    Bună ziua {displayName},

                    Tokenul git numit {tokenName} a fost revocat. Un client git care îl
                    folosește încă este refuzat de acum înainte.

                    {siteUrl}
                    """),
            }),

        // Who reaches the git server is decided in SilexGIS and carried there by the reconciliation;
        // when it has not run for a while, people who lost access here may still have it there.
        new(
            NotifyGitServerStale,
            MessageChannel.Email,
            "To full administrators: access on the installation's git server has not been updated for three of its intervals.",
            [AppName, DisplayName, "since", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "{appName} has not updated access on the git server",
                    """
                    Hello {displayName},

                    SilexGIS has not updated access on the git server since {since}. People who lost
                    access here may still have it there.

                    The git server page says what the last attempt met:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "{appName} nu a mai actualizat accesul pe serverul git",
                    """
                    Bună ziua {displayName},

                    SilexGIS nu a mai actualizat accesul pe serverul git din {since}. Persoanele care
                    au pierdut accesul aici îl pot avea încă acolo.

                    Pagina serverului git arată ce a întâlnit ultima încercare:

                    {siteUrl}
                    """),
            }),

        // A repository on the git server that SilexGIS did not make is closed by the machine and
        // never deleted by it; the administrators decide. The notice names no repository: it
        // travels by e-mail, and the page lists them.
        new(
            NotifyGitServerUnowned,
            MessageChannel.Email,
            "To full administrators: the git server holds repositories SilexGIS did not make; they were closed.",
            [AppName, DisplayName, "count", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The git server of {appName} holds repositories it did not make",
                    """
                    Hello {displayName},

                    The git server holds {count} repositories that SilexGIS did not create. They have
                    been closed. See the git server page:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Serverul git al {appName} conține depozite pe care nu le-a creat",
                    """
                    Bună ziua {displayName},

                    Serverul git conține {count} depozite pe care SilexGIS nu le-a creat. Au fost
                    închise. Vezi pagina serverului git:

                    {siteUrl}
                    """),
            }),

        // The database is older than the git data: the repository may hold surveys of caves the
        // database no longer knows it covered. Names no repository, as the unowned notice does not:
        // it travels by e-mail, and the page lists them.
        new(
            NotifyGitServerHeld,
            MessageChannel.Email,
            "To full administrators: repositories on the git server hold data newer than the database; access to them is only being taken away until an administrator releases them.",
            [AppName, DisplayName, "count", SiteUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The git server of {appName} holds data newer than its database",
                    """
                    Hello {displayName},

                    {count} repositories on the git server hold changes the database does not know
                    about: the database seems to have been restored from an earlier moment than the
                    git server. Until an administrator looks and releases them, SilexGIS only takes
                    access to them away and gives none. See the git server page:

                    {siteUrl}
                    """),
                ["ro"] = new(
                    "Serverul git al {appName} are date mai noi decât baza de date",
                    """
                    Bună ziua {displayName},

                    {count} depozite de pe serverul git au modificări pe care baza de date nu le
                    cunoaște: baza de date pare restaurată dintr-un moment mai vechi decât serverul
                    git. Până când un administrator le verifică și le eliberează, SilexGIS doar
                    retrage accesul la ele și nu dă acces nimănui. Vezi pagina serverului git:

                    {siteUrl}
                    """),
            }),

        new(
            NotifyDigest,
            MessageChannel.Email,
            "The daily summary, for people who asked for one message a day rather than each as it happens.",
            [AppName, DisplayName, "itemCount", "items", SiteUrl, UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Your {appName} summary: {itemCount} update(s)",
                    """
                    Hello {displayName},

                    Here is what happened on {appName} since your last summary:

                    {items}

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Rezumatul tău {appName}: {itemCount} noutăți",
                    """
                    Bună ziua {displayName},

                    Iată ce s-a întâmplat pe {appName} de la ultimul rezumat:

                    {items}

                    {siteUrl}

                    {unsubscribeUrl}
                    """),
            }),

        // Names the link and nothing it holds, as the failure notice does; the sentence is the same
        // for both limits, which an administrator tells apart on the cave's page and the settings page.
        new(
            NotifyPipelineRunStoreFull,
            MessageChannel.Email,
            "A build of a repository linked to a cave was not started because the space builds may take is full.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The build of {projectName} was not started: no space left",
                    """
                    Hello {displayName},

                    A build of the repository {projectName}, linked to the cave {caveName} on
                    {appName}, was not started: the repository's builds, or all repositories'
                    builds together, have no space left. Older builds are removed to make room,
                    but each repository's newest builds and the builds kept by hand are never
                    removed. A build can stop being kept on the cave's page, or an administrator
                    can raise the limit on the settings page, under Repository builds.

                    The cave's page shows the build:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Construirea {projectName} nu a fost pornită: nu mai este spațiu",
                    """
                    Bună ziua {displayName},

                    O construire a depozitului {projectName}, legat de peștera {caveName} pe
                    {appName}, nu a fost pornită: construirile depozitului, sau ale tuturor
                    depozitelor împreună, nu mai au spațiu. Construirile mai vechi sunt șterse
                    pentru a face loc, dar cele mai noi construiri ale fiecărui depozit și cele
                    păstrate anume nu sunt șterse niciodată. Păstrarea unei construiri poate fi
                    anulată în pagina peșterii, sau un administrator poate mări limita în pagina
                    de setări, la Construiri din depozite.

                    Pagina peșterii arată construirea:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Names the link and sizes and nothing the builds hold, as the refused-build notice does.
        new(
            NotifyPipelineProjectStore,
            MessageChannel.Email,
            "One repository linked to a cave: its builds reached the warning percentage of its space limit, or the limit itself.",
            [AppName, DisplayName, "projectName", "caveName", "used", "cap", "percent", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The builds of {projectName} use {percent}% of their space",
                    """
                    Hello {displayName},

                    The builds of the repository {projectName}, linked to the cave {caveName} on
                    {appName}, use {used} of {cap} ({percent}%). The oldest builds will be
                    removed to make room; keep a build to protect it. When the newest and the kept
                    builds alone fill the space, new builds are refused.

                    The cave's page shows the builds:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Construirile {projectName} ocupă {percent}% din spațiul lor",
                    """
                    Bună ziua {displayName},

                    Construirile depozitului {projectName}, legat de peștera {caveName} pe
                    {appName}, ocupă {used} din {cap} ({percent}%). Cele mai vechi construiri vor
                    fi șterse pentru a face loc; o construire păstrată anume este ferită de
                    ștergere. Când cele mai noi construiri și cele păstrate umplu singure spațiul,
                    construirile noi sunt refuzate.

                    Pagina peșterii arată construirile:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Names the link and the step and nothing of what failed: a build's own words can quote the
        // repository's files, and those are for the cave's page, where they are read under its rules.
        new(
            NotifyPipelineRunFailed,
            MessageChannel.Email,
            "A build of a repository linked to a cave failed.",
            [AppName, DisplayName, "projectName", "caveName", "stepName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The build of {projectName} failed",
                    """
                    Hello {displayName},

                    The build of the repository {projectName}, linked to the cave {caveName} on
                    {appName}, failed at the step {stepName}. The cave's page shows the build and
                    what went wrong:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Construirea {projectName} nu a reușit",
                    """
                    Bună ziua {displayName},

                    Construirea depozitului {projectName}, legat de peștera {caveName} pe {appName},
                    nu a reușit la pasul {stepName}. Pagina peșterii arată construirea și ce nu a
                    mers:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Says that the trial ended and not how: the outcome and the figures are on the join's page,
        // which asks its reader's rights again.
        new(
            NotifyPipelineJoinTrialEnded,
            MessageChannel.Email,
            "The trial build of a survey being joined to a linked repository has ended.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Trial finished: joining a survey to {projectName}",
                    """
                    Hello {displayName},

                    The trial of your survey joined to the repository {projectName}, linked to the
                    cave {caveName} on {appName}, has finished. The page of the join shows how it
                    went:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Proba s-a încheiat: racordarea unei topografii la {projectName}",
                    """
                    Bună ziua {displayName},

                    Proba topografiei tale racordate la depozitul {projectName}, legat de peștera
                    {caveName} pe {appName}, s-a încheiat. Pagina racordării arată cum a ieșit:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Sent the moment a link changes hands: nothing waits for the new owner to accept, so the
        // message is where they learn what they now hold and what it costs them.
        new(
            NotifyPipelineProjectHandedOver,
            MessageChannel.Email,
            "A repository linked to a cave was handed to the recipient, who now owns it.",
            [AppName, DisplayName, ActorName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "You now own the repository {projectName}",
                    """
                    Hello {displayName},

                    {actorName} handed you the repository {projectName}, linked to the cave
                    {caveName} on {appName}. You now own it: builds made automatically when its
                    branch changes are made in your name, and your account cannot be deleted while
                    you own it. The saved access token stays in use; replace it if it was somebody's
                    personal one. You may hand the repository on, or back, from the cave's page:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Acum ești proprietarul depozitului {projectName}",
                    """
                    Bună ziua {displayName},

                    {actorName} ți-a predat depozitul {projectName}, legat de peștera {caveName}
                    pe {appName}. Acum îți aparține: construirile făcute automat când i se schimbă
                    ramura se fac în numele tău, iar contul tău nu poate fi șters cât timp îl deții.
                    Tokenul de acces salvat rămâne în folosință; înlocuiește-l dacă era personal al
                    cuiva. Poți preda depozitul mai departe, sau înapoi, de pe pagina peșterii:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Automatic publishing writes a cave in one person's name. A change of what is built by
        // anybody else stops that or moves it to them; the person whose name it ran in learns it
        // here. Neither who made the change nor what it was is said: the cave's page shows the
        // repository's settings to whoever may read them.
        new(
            NotifyPipelineAutoPublishSwitchedOff,
            MessageChannel.Email,
            "Automatic publishing of a repository linked to a cave, in the recipient's name, was switched off because somebody else changed what it builds.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Automatic publishing of {projectName} was switched off",
                    """
                    Hello {displayName},

                    The builds of the repository {projectName}, linked to the cave {caveName} on
                    {appName}, were published automatically in your name. Somebody else changed
                    where the repository is fetched from, or its settings, so its builds now wait
                    for somebody to publish them. Look at the change before you switch automatic
                    publishing on again:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Publicarea automată pentru {projectName} a fost oprită",
                    """
                    Bună ziua {displayName},

                    Construirile depozitului {projectName}, legat de peștera {caveName} pe
                    {appName}, erau publicate automat în numele tău. Altcineva a schimbat de unde
                    este preluat depozitul, sau setările lui, așa că acum construirile așteaptă să
                    le publice cineva. Uită-te la schimbare înainte să pornești din nou publicarea
                    automată:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyPipelineAutoPublishTakenOver,
            MessageChannel.Email,
            "Automatic publishing of a repository linked to a cave now runs in somebody else's name than the recipient's, who changed what it builds.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Automatic publishing of {projectName} is no longer in your name",
                    """
                    Hello {displayName},

                    The builds of the repository {projectName}, linked to the cave {caveName} on
                    {appName}, were published automatically in your name. Somebody else who may
                    publish it changed where it is fetched from, or its settings, and its builds are
                    now published automatically in their name. The cave's page shows the
                    repository:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Publicarea automată pentru {projectName} nu mai este în numele tău",
                    """
                    Bună ziua {displayName},

                    Construirile depozitului {projectName}, legat de peștera {caveName} pe
                    {appName}, erau publicate automat în numele tău. Altcineva care îl poate publica
                    a schimbat de unde este preluat, sau setările lui, iar acum construirile sunt
                    publicate automat în numele acelei persoane. Pagina peșterii arată depozitul:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // A watcher is told that the cave's map changed and where to look, and nothing else: not
        // which repository, release, figure or person, nor what changed. The cave is all a watch is
        // of, and the cave's page shows the rest to whoever may read it.
        new(
            NotifyCaveMapUpdated,
            MessageChannel.Email,
            "The map of a cave the recipient watches was updated.",
            [AppName, DisplayName, "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The map of {caveName} was updated",
                    """
                    Hello {displayName},

                    The map of {caveName} was updated on {appName}. You are told because you watch
                    this cave; the cave's page shows it:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Harta peșterii {caveName} a fost actualizată",
                    """
                    Bună ziua {displayName},

                    Harta peșterii {caveName} a fost actualizată pe {appName}. Primești acest mesaj
                    pentru că urmărești această peșteră; pagina peșterii o arată:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyPipelineWebhookPaused,
            MessageChannel.Email,
            "An outside address that repository builds are told to paused itself.",
            [AppName, DisplayName, "endpointName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Messages to {endpointName} are paused",
                    """
                    Hello {displayName},

                    {appName} stopped sending messages to the outside address {endpointName}: it
                    failed too many times in a row, answered that it is gone, or its secret can no
                    longer be read. The page of outside addresses says why, and has Resume:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Mesajele către {endpointName} sunt în pauză",
                    """
                    Bună ziua {displayName},

                    {appName} a oprit trimiterea mesajelor către adresa externă {endpointName}: a
                    eșuat de prea multe ori la rând, a răspuns că nu mai există sau secretul ei nu
                    mai poate fi citit. Pagina adreselor externe arată de ce și are butonul Reia:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyPipelineReleaseWaiting,
            MessageChannel.Email,
            "A release of a repository linked to a cave is built and waits to be published.",
            [AppName, DisplayName, "projectName", "caveName", "releaseNumber", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Release {releaseNumber} of {projectName} waits to be published",
                    """
                    Hello {displayName},

                    Release {releaseNumber} of {projectName} ({caveName}) is built and waits to be
                    published on {appName}. Nothing of it reaches the cave until somebody who may
                    publish the repository publishes it, from the cave's page:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Versiunea {releaseNumber} din {projectName} așteaptă publicarea",
                    """
                    Bună ziua {displayName},

                    Versiunea {releaseNumber} din {projectName} ({caveName}) este construită și
                    așteaptă publicarea pe {appName}. Nimic din ea nu ajunge la peșteră până nu o
                    publică cineva care are dreptul să publice depozitul, de pe pagina peșterii:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // The address of the share is never in the message: a mail is read in places a share's
        // address must not reach, and the people told find the share on the cave's page.
        new(
            NotifyPipelineShareMade,
            MessageChannel.Email,
            "A public share of a repository linked to a cave was made and waits for a full administrator to open it.",
            [AppName, DisplayName, ActorName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "A public share of {projectName} waits to be opened",
                    """
                    Hello {displayName},

                    {actorName} made a public share of {projectName} ({caveName}) on {appName}.
                    It opens when a full administrator has looked at it. The cave's page shows the
                    share and its files:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "O partajare publică pentru {projectName} așteaptă să fie deschisă",
                    """
                    Bună ziua {displayName},

                    {actorName} a făcut o partajare publică pentru {projectName} ({caveName}) pe
                    {appName}. Se deschide după ce un administrator deplin a verificat-o. Pagina
                    peșterii arată partajarea și fișierele ei:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // As above, no address of the share: the people told find it on the cave's page and on the
        // administrators' tab, marked until one of them looks again.
        new(
            NotifyPipelineSharePublished,
            MessageChannel.Email,
            "A publication changed a file of an open public share; it is public already and no full administrator has looked at it.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "A public share of {projectName} serves a newly published file",
                    """
                    Hello {displayName},

                    A new publication of {projectName} ({caveName}) on {appName} changed a file of
                    one of its open public shares. The share stays open: the new file is public
                    already, and no full administrator has looked at it. The share is marked as
                    published since it was opened until one of you looks again; the cave's page shows
                    the share and its files:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "O partajare publică pentru {projectName} servește un fișier publicat din nou",
                    """
                    Bună ziua {displayName},

                    O nouă publicare a {projectName} ({caveName}) pe {appName} a schimbat un fișier
                    al uneia dintre partajările ei publice deschise. Partajarea rămâne deschisă:
                    fișierul nou este deja public și niciun administrator deplin nu s-a uitat la el.
                    Partajarea rămâne marcată ca publicată de la deschidere până când unul dintre voi
                    se uită din nou; pagina peșterii arată partajarea și fișierele ei:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // Why it is paused is not said here: the reason is a code whose sentence the cave's page
        // shows in the reader's own language, and a template cannot choose a sentence per code.
        new(
            NotifyPipelinePublishPaused,
            MessageChannel.Email,
            "Automatic publishing of a repository linked to a cave is paused until somebody publishes by hand.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Automatic publishing of {projectName} is paused",
                    """
                    Hello {displayName},

                    Automatic publishing of {projectName} ({caveName}) on {appName} is paused: its
                    builds wait for somebody to publish them. The cave's page says why, and
                    publishing a build by hand there starts it again:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Publicarea automată pentru {projectName} este în pauză",
                    """
                    Bună ziua {displayName},

                    Publicarea automată pentru {projectName} ({caveName}) pe {appName} este în pauză:
                    construcțiile așteaptă să le publice cineva. Pagina peșterii spune de ce, iar
                    publicarea de mână a unei construcții acolo o pornește din nou:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        new(
            NotifyPipelineModelUnreadable,
            MessageChannel.Email,
            "A release of a repository linked to a cave was published, but its 3D model could not be read.",
            [AppName, DisplayName, "projectName", "caveName", "releaseNumber", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "The 3D model of {projectName} could not be read",
                    """
                    Hello {displayName},

                    Release {releaseNumber} of {projectName} ({caveName}) was published on
                    {appName}, but its 3D model could not be read. Roll back to the release before
                    it, from the cave's page:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Modelul 3D din {projectName} nu a putut fi citit",
                    """
                    Bună ziua {displayName},

                    Versiunea {releaseNumber} din {projectName} ({caveName}) a fost publicată pe
                    {appName}, dar modelul ei 3D nu a putut fi citit. Reveniți la versiunea
                    dinaintea ei, de pe pagina peșterii:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),

        // As the paused notice: the reason is a code, shown in the reader's language on the page.
        new(
            NotifyPipelinePublishFailed,
            MessageChannel.Email,
            "A publication of a repository linked to a cave failed and changed nothing.",
            [AppName, DisplayName, "projectName", "caveName", "url", UnsubscribeUrl],
            new Dictionary<string, MessageTemplateText>
            {
                ["en"] = new(
                    "Publishing {projectName} failed",
                    """
                    Hello {displayName},

                    Publishing {projectName} ({caveName}) on {appName} failed, and nothing of the
                    cave was changed. The cave's page says why:

                    {url}

                    {unsubscribeUrl}
                    """),
                ["ro"] = new(
                    "Publicarea pentru {projectName} a eșuat",
                    """
                    Bună ziua {displayName},

                    Publicarea pentru {projectName} ({caveName}) pe {appName} a eșuat, iar peștera
                    nu a fost schimbată. Pagina peșterii spune de ce:

                    {url}

                    {unsubscribeUrl}
                    """),
            }),
    ];

    /// <summary>
    /// Messages written twice, each paired with the entry carrying the second wording. The first
    /// of a pair is the message a producer queues; the second exists only to be rendered when
    /// that message travels on a transport the first was not written for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A text message is not a short email. It has no subject, it is billed by the character, and
    /// it arrives on a screen with no formatting and no way to open a second thing — so a message
    /// that may go both ways has to be written twice. The second wording is a catalogue entry of
    /// its own rather than an extra field on the first, for three reasons that all point the same
    /// way. It declares its own placeholders, and that list is the ceiling on what a wording may
    /// emit, so one shared list would raise the ceiling for both to whatever the wider one needs.
    /// It is rewritten by an operator through the same lookup as every other wording, which is a
    /// key and a language and nothing else, so nothing about the editor, its route or its storage
    /// has to learn that some messages are written more than once. And every guard over this
    /// catalogue reads a definition's key, channel and declared placeholders — so wording added
    /// this way is swept by all of them the day it lands, rather than after somebody remembers to
    /// teach each one a new shape.
    /// </para>
    /// <para>
    /// What must not follow from this is a producer choosing between two names. A producer writes
    /// down what happened and who it concerns; which transports will carry that, and therefore
    /// which wording is rendered, is settled far downstream of anything a feature knows. So the
    /// pairing is resolved here, by whatever is about to hand the message over.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<(string Message, string Wording)> SecondWordings { get; } =
    [
        (NotifyGroupAnnouncement, NotifyGroupAnnouncementSms),
        (NotifyTripCalloutOverdue, NotifyTripCalloutOverdueSms),
    ];

    /// <summary>
    /// The wording of <paramref name="templateKey"/> that <paramref name="channel"/> can carry, or
    /// null when this message has no form that travels that way.
    /// </summary>
    /// <remarks>
    /// Asked twice by whatever sends: once to decide whether it is willing to carry the message at
    /// all, and again to name the wording it renders. Both answers come from here, so they cannot
    /// disagree, and a message with no wording for a transport is simply not carried by it rather
    /// than carried badly.
    /// </remarks>
    public static MessageTemplateDefinition? On(string templateKey, MessageChannel channel)
    {
        var definition = Find(templateKey);
        if (definition is null || definition.Channel == channel)
        {
            return definition;
        }

        foreach (var (message, wording) in SecondWordings)
        {
            if (string.Equals(message, templateKey, StringComparison.Ordinal)
                && Find(wording) is { } second
                && second.Channel == channel)
            {
                return second;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether this entry exists only as another message's wording. Nothing queues one: it is
    /// reached through the message it belongs to, and carries that message's subject, target and
    /// values rather than any of its own.
    /// </summary>
    public static bool IsSecondWording(string key) =>
        SecondWordings.Any(pair => string.Equals(pair.Wording, key, StringComparison.Ordinal));

    public static MessageTemplateDefinition? Find(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>The shipped wording, falling back to English for a locale a template lacks.</summary>
    public static MessageTemplateText Default(MessageTemplateDefinition definition, string locale) =>
        definition.Defaults.TryGetValue(Normalise(locale), out var text)
            ? text
            : definition.Defaults[FallbackLocale];

    /// <summary>
    /// Reduces "ro-RO" to "ro" and anything unrecognised to English, so a user whose locale
    /// drifted (or arrived from a provider claim) still receives readable mail.
    /// </summary>
    public static string Normalise(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return FallbackLocale;
        }

        var primary = locale.Split('-')[0].Trim().ToLowerInvariant();
        return Locales.Contains(primary) ? primary : FallbackLocale;
    }
}
