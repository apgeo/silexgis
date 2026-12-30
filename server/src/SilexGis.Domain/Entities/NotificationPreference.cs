// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// Kinds of event a user can be notified about. Each one corresponds to something the
/// application already does — no category exists without a producer.
/// Stored as smallint; values are part of the schema contract — do not renumber.
/// </summary>
public enum NotificationCategory : short
{
    /// <summary>Added to or removed from a caving group, or the member's caving group role changed.</summary>
    CavingGroupMembership = 0,

    /// <summary>Someone granted the user access to an object, or changed a grant they hold.</summary>
    PermissionGranted = 1,

    /// <summary>The user was listed as a participant on a trip log.</summary>
    TripParticipation = 2,

    /// <summary>A background job the user started finished or failed (imports, raster conversion).</summary>
    JobCompleted = 3,

    /// <summary>
    /// Changes to the account's own credentials — email, password, two-factor, linked logins.
    /// Cannot be switched off; see <see cref="NotificationCategories.IsUserConfigurable"/>.
    /// </summary>
    SecurityAlerts = 4,

    /// <summary>
    /// A trip being planned concerns the user: they were invited to it, or one they are on
    /// changed or was called off. One category rather than one per message, because a
    /// preference is per category — so the category count is how finely somebody can mute.
    /// </summary>
    TripPlanning = 5,

    /// <summary>
    /// A party is overdue: the time they said they would be back has passed and nobody has
    /// stood the alarm down. Kept apart from the rest of trip planning precisely because a
    /// preference is per category — folded in with reminders and invitations, somebody who
    /// muted the chatter would have muted this too.
    /// Cannot be switched off or deferred; see <see cref="NotificationCategories.IsUserConfigurable"/>.
    /// </summary>
    TripCallout = 6,

    /// <summary>
    /// Somebody replied to a comment this user wrote. Kept apart from
    /// <see cref="CommentOnMine"/> deliberately: one category would make a busy document's
    /// traffic and a direct answer to something you said the same setting, and the first thing
    /// anyone does with that is switch it off — losing the answer along with the traffic.
    /// </summary>
    CommentReply = 7,

    /// <summary>
    /// Somebody commented on something this user owns. The quieter half of the pair: it reports
    /// that a conversation is happening on your own upload, which is worth knowing and is not
    /// the same thing as being spoken to.
    /// </summary>
    CommentOnMine = 8,

    /// <summary>
    /// Somebody with the right to do so wrote to a caving group this person is on the roster of.
    /// The first message here that is a deliberate broadcast rather than a side effect of a
    /// change: everything else reports something that happened to one person, and this one
    /// reports something somebody decided to say to everybody. Which is why it is the category
    /// whose fan-out has to be bounded rather than merely correct.
    /// </summary>
    GroupAnnouncement = 9,

    /// <summary>
    /// A trip this person is on was published: somebody minted a link that opens a page about it
    /// needing no account.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A category of its own rather than a second use of <see cref="TripParticipation"/>, because a
    /// preference is per category and those two are not the same question. Being added to a roster
    /// is club administration, and somebody who muted it has said they do not care about roster
    /// churn; they have not said anything about their real name being put in front of the internet
    /// by an installation whose default is to publish it. Folding the two together would let the
    /// first choice silently make the second.
    /// </para>
    /// <para>
    /// <b>And it is the reader's own choice to mute, unlike the two that cannot be.</b> Those two
    /// are unmutable for reasons that do not hold here: a security alert because an attacker
    /// holding a session would otherwise silence the warning about the account they are taking
    /// over, and an overdue alarm because it exists to be heard when nobody is answering. Neither
    /// has an analogue here — there is no adversary who benefits from this being quiet, and the
    /// only person a mute affects is the one who chose it. A club that publishes every trip would
    /// otherwise send a member a message they cannot stop, which is a real cost paid by the same
    /// people this category exists to serve. What remains unmutable is the trip's own page, which
    /// says a trip is published to everybody who can read it and needs nobody's preference.
    /// </para>
    /// </remarks>
    TripPublished = 10,

    /// <summary>
    /// A trip recorded on a phone could not be made into a trip report on its own: a scanned place
    /// is unknown, a place's depth fits no single station, or a phone user is mapped to nobody. Or
    /// a recording already made into a report changed afterwards. Either way a person has to look.
    /// </summary>
    /// <remarks>
    /// Sent to the people who look after what phones send and to the account whose upload brought
    /// the recording. Mutable like every other category: missing one costs a flag that stays on
    /// the trip until somebody clears it, not a party nobody went to find.
    /// </remarks>
    TripNeedsAttention = 11,

    /// <summary>
    /// An account whose uploads are reviewed sent something, and it waits for a reviewer: nothing
    /// of it is written until somebody who may decide about uploads has.
    /// </summary>
    /// <remarks>
    /// Sent to the people who may decide about uploads, once per held batch. Mutable: a reviewer
    /// who would rather watch the queue than their mailbox loses nothing, since a held batch waits
    /// for as long as it takes.
    /// </remarks>
    UploadAwaitingReview = 12,

    /// <summary>
    /// A reviewer decided about something this account uploaded while under review — accepted
    /// it, turned it down, or accepted what could then not be written.
    /// </summary>
    /// <remarks>Sent to the account that uploaded, once per decision on a batch.</remarks>
    UploadReviewed = 13,

    /// <summary>
    /// An expedition this person is on the roster of was changed, or called off, while people
    /// were expecting it to go ahead.
    /// </summary>
    /// <remarks>
    /// A category of its own rather than a second use of <see cref="TripPlanning"/>: a camp is a
    /// fortnight with a roster of its own, and somebody who has muted the traffic of single trips
    /// has said nothing about the one thing that moves their whole summer. Mutable like the other
    /// planning notices — the camp's page keeps the change whether or not the message is read.
    /// </remarks>
    ExpeditionUpdate = 14,

    /// <summary>
    /// The installation's storage is filling up: a cap (the whole file store's, or the one on
    /// point clouds) passed its notice or warning percentage, or a disk the files or the processing
    /// worker write to is running short of free space. Sent to administrators only, once each time
    /// a level is crossed upwards.
    /// </summary>
    /// <remarks>
    /// A category of its own because it is the one message here that is about the installation
    /// rather than about something a person did or is part of, and an administrator who mutes
    /// comment traffic has said nothing about wanting to hear that the disk is nearly full. It stays
    /// mutable: an installation with two administrators may well agree that one of them watches it.
    /// </remarks>
    StorageAlert = 15,

    /// <summary>
    /// The map of a cave the reader watches was updated: something was published to it. Sent only
    /// to people who asked, by watching the cave, and only while they may see its surveys; the
    /// message names the cave and nothing else.
    /// </summary>
    MapUpdated = 16,
}

/// <summary>
/// Every way a notification can reach a person, as bit flags.
/// </summary>
/// <remarks>
/// <para>
/// This is the vocabulary of the preference matrix, and it deliberately differs from
/// <see cref="NotificationChannel"/>: in-app belongs here and not there, because a preference is a
/// question about where somebody wants to hear things, whereas a delivery row exists only for a
/// thing that leaves the installation and can fail on the way out. In-app can do neither — the
/// notification row's own existence is its in-app presence.
/// </para>
/// <para>
/// Bit flags rather than a plain enum because which channels a category may <em>ever</em> use is a
/// ceiling expressed as a set (see <see cref="NotificationCategories.Ceiling"/>). Narrowing that
/// ceiling further — an administrator forbidding a channel across the installation, say — then
/// becomes one intersection at one call site rather than a rewrite of everything that reads a
/// preference.
/// </para>
/// <para>
/// Stored as smallint on a preference row, always as exactly one bit. Values are part of the
/// schema contract — do not renumber.
/// </para>
/// </remarks>
[Flags]
public enum NotificationChannelKind : short
{
    /// <summary>No channel at all. A category resolved to this reaches the reader nowhere.</summary>
    None = 0,

    /// <summary>The inbox inside the application. Always present: it has no transport to fail.</summary>
    InApp = 1,

    /// <summary>Electronic mail.</summary>
    Email = 2,

    /// <summary>
    /// Text message. The one channel here that costs the operator money per message, which is why
    /// it is named in <see cref="NotificationChannelKinds.Paid"/> and why two categories have it
    /// in their ceiling rather than all of them: the announcement somebody composes and aims at a
    /// roster, and the overdue-party alarm, which is the one message whose reader may be standing
    /// somewhere with no data. Being in a ceiling is not the same as being reachable: a paid
    /// channel is additionally masked out unless the installation has said it will pay for that
    /// kind of message, so an installation that has not said so resolves this to nothing however
    /// many accounts have a number — except for the alarm, which needs a gateway and no further
    /// agreement (see <see cref="NotificationCategories.IsExemptFromPaidSwitch"/>). And it is not
    /// the same as being on, either — a paid channel is off for every account until that account
    /// chooses it, including for a category nobody may switch off.
    /// </summary>
    Sms = 4,
}

/// <summary>
/// What a person has chosen for one category on one channel: nothing, as it happens, or gathered
/// into a daily summary. Stored as smallint — do not renumber.
/// </summary>
/// <remarks>
/// Three states rather than two booleans, so "a daily summary of a category whose mail is switched
/// off" cannot be written down at all. That invariant is the reason for the shape: expressed as an
/// enabled bit plus a digest bit it would be a rule somebody has to remember to enforce on every
/// write, and the first write that forgot would be silent.
/// </remarks>
public enum NotificationChannelChoice : short
{
    /// <summary>Do not reach me here about this.</summary>
    Off = 0,

    /// <summary>One message per event, as it happens.</summary>
    Immediate = 1,

    /// <summary>
    /// Gathered into one message a day. Only meaningful on a channel that can hold something back
    /// and batch it; see <see cref="NotificationChannelKinds.CanDefer"/>.
    /// </summary>
    Daily = 2,
}

/// <summary>The channel vocabulary and what each channel can do, in one place.</summary>
public static class NotificationChannelKinds
{
    /// <summary>
    /// Every channel, one bit each, in the order a settings page reads best: the one that always
    /// works first. <see cref="NotificationChannelKind.None"/> is not a channel and is absent.
    /// </summary>
    public static IReadOnlyList<NotificationChannelKind> All { get; } =
    [
        NotificationChannelKind.InApp,
        NotificationChannelKind.Email,
        NotificationChannelKind.Sms,
    ];

    /// <summary>Every channel at once — the widest a ceiling can be.</summary>
    public static NotificationChannelKind Everything { get; } =
        NotificationChannelKind.InApp | NotificationChannelKind.Email | NotificationChannelKind.Sms;

    /// <summary>
    /// The channels that cost the operator money for every message that leaves. One home for the
    /// question, because two things ask it and must agree: what an installation has to switch on
    /// deliberately before it can be reached at all, and what counts against the day's ceiling on
    /// spending. A channel added here is refused everywhere until somebody chooses to pay for it,
    /// which is the safe direction to be wrong in. The overdue-party alarm is outside both, by
    /// name and in one place: <see cref="NotificationCategories.IsExemptFromPaidSwitch"/>.
    /// </summary>
    public static NotificationChannelKind Paid { get; } = NotificationChannelKind.Sms;

    /// <summary>
    /// Whether a channel can hold messages back and send them as one. Only email can: an inbox
    /// entry appears when the event happens because it is the event's own record, and a batched
    /// text message would be one long message rather than a summary anybody reads.
    /// </summary>
    public static bool CanDefer(NotificationChannelKind channel) =>
        channel is NotificationChannelKind.Email;

    /// <summary>Whether a set names exactly one channel — what a stored preference row must hold.</summary>
    public static bool IsSingle(NotificationChannelKind channel) =>
        channel is not NotificationChannelKind.None &&
        (channel & (channel - 1)) == 0 &&
        (Everything & channel) == channel;

    /// <summary>The bits set in a channel set, as single channels, in <see cref="All"/> order.</summary>
    public static IEnumerable<NotificationChannelKind> Split(NotificationChannelKind channels) =>
        All.Where(channel => (channels & channel) == channel);

}

/// <summary>The notification vocabulary and its defaults, in one place.</summary>
public static class NotificationCategories
{
    public static IReadOnlyList<NotificationCategory> All { get; } = [.. Enum.GetValues<NotificationCategory>()];

    /// <summary>
    /// Which channels a category may ever use.
    /// </summary>
    /// <remarks>
    /// A shipped constant, not a setting: it says what the category is <em>for</em>, and a
    /// notification about a caving group is not worth a text message whoever is reading it. A
    /// channel outside this set can never be chosen, however a preference row got written — which
    /// is what makes a row left behind by a narrowed ceiling inert rather than a fault.
    /// </remarks>
    public static NotificationChannelKind Ceiling(NotificationCategory category) => category switch
    {
        NotificationCategory.CavingGroupMembership => InboxAndMail,
        NotificationCategory.PermissionGranted => InboxAndMail,
        NotificationCategory.TripParticipation => InboxAndMail,
        // Not a text message, whatever the subject's weight. This reports something that has just
        // been made permanent enough to be archived; it is not an hour-critical thing somebody
        // needs while standing outside a cave with no data, which is the only argument this
        // application accepts for spending an operator's money per recipient.
        NotificationCategory.TripPublished => InboxAndMail,
        NotificationCategory.TripNeedsAttention => InboxAndMail,
        NotificationCategory.UploadAwaitingReview => InboxAndMail,
        NotificationCategory.UploadReviewed => InboxAndMail,
        NotificationCategory.JobCompleted => InboxAndMail,
        NotificationCategory.SecurityAlerts => InboxAndMail,
        NotificationCategory.TripPlanning => InboxAndMail,
        NotificationCategory.ExpeditionUpdate => InboxAndMail,
        NotificationCategory.StorageAlert => InboxAndMail,
        NotificationCategory.MapUpdated => InboxAndMail,
        // An overdue party, and the one message with a safety argument for reaching a phone:
        // whoever is going to drive to a cave entrance is standing outside with no data, where a
        // text arrives and a mailbox does not. Naming the channel here makes it permissible and
        // nothing more — it costs money, so it stays off until the account whose number it is
        // chooses it. An alarm that started texting everybody who ever set up a sign-in code would
        // be reading this line as consent, and a number confirmed to sign in with was never
        // offered as a contact address. The installation's own agreement to pay is not asked for
        // here: having a gateway is enough, because the switch it would be asked through is about
        // announcements.
        NotificationCategory.TripCallout => InboxAndMail | NotificationChannelKind.Sms,
        NotificationCategory.CommentReply => InboxAndMail,
        NotificationCategory.CommentOnMine => InboxAndMail,
        // The other category whose ceiling names a channel that charges for every message. An
        // announcement is the one thing here somebody composes and aims at a roster, and a club
        // whose meeting place has changed at short notice has a real argument for a text. Naming
        // it here only says the category may use it: whether this installation will pay for it is
        // a separate answer, intersected in at the same one place the ceiling is, and off until
        // somebody says otherwise.
        NotificationCategory.GroupAnnouncement => InboxAndMail | NotificationChannelKind.Sms,
        // A category added to the enum but not named here reaches nobody anywhere, rather than
        // surprising everyone with messages they never asked for.
        _ => NotificationChannelKind.None,
    };

    /// <summary>
    /// Whether a category may use a channel that charges without the installation having switched
    /// paid messages on, and outside the day's ceiling on what they may cost.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The overdue-party alarm and nothing else. The switch and the ceiling exist to keep a
    /// message somebody composes for a whole roster from becoming a bill, and an operator who
    /// declines that has not said that a party which never came back is not worth a text. So the
    /// alarm goes wherever a gateway is configured, is refused by no count, and takes nothing from
    /// what announcements may spend that day. What it does not skip is the reader: a paid channel
    /// still starts off, and only somebody who asked to be texted about this is.
    /// </para>
    /// <para>
    /// Named one by one and answering no for everything else, including a category added to the
    /// enum tomorrow. A rule written over a property — safety categories, categories nobody may
    /// switch off — would hand this exemption, and the bill, to the next category that happened to
    /// have the property.
    /// </para>
    /// </remarks>
    public static bool IsExemptFromPaidSwitch(NotificationCategory category) =>
        category is NotificationCategory.TripCallout;

    /// <summary>
    /// What a category is set to on a channel for somebody who has never touched their settings.
    /// Also what a channel with no stored row is worth, so a partially-saved matrix behaves
    /// predictably rather than reading as "everything off".
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything a category may use is on, immediately — <b>except a channel that costs money</b>.
    /// The inbox is on for every category by deliberate choice: it costs the reader nothing until
    /// they open it, and a person who has never opened the settings page should still find their
    /// notifications somewhere.
    /// </para>
    /// <para>
    /// A paid channel defaults to off, and the reason is consent rather than cost. The only number
    /// this installation holds is the one an account confirmed to sign in with; it is never offered
    /// as a contact address, and confirming it proves the number belongs to the person, not that
    /// they agreed to be texted. Defaulting it on would mean that the day an operator configures a
    /// gateway, every member who ever set up two-factor sign-in starts receiving messages they
    /// never asked for, at that operator's expense. So somebody chooses it, or it does not happen —
    /// which is the same direction <see cref="NotificationChannelKinds.Paid"/> is wrong in
    /// everywhere else.
    /// </para>
    /// <para>
    /// The cost of this choice is real and accepted: a paid channel is inert for every account that
    /// has never opened the settings page, so an installation that starts paying for one sees
    /// nothing happen until its members opt in.
    /// </para>
    /// </remarks>
    public static NotificationChannelChoice Default(
        NotificationCategory category, NotificationChannelKind channel) =>
        (Ceiling(category) & channel) == channel
        && NotificationChannelKinds.IsSingle(channel)
        && (NotificationChannelKinds.Paid & channel) != channel
            ? SummarisedByDefault(category, channel) ? NotificationChannelChoice.Daily : NotificationChannelChoice.Immediate
            : NotificationChannelChoice.Off;

    /// <summary>
    /// Whether a category's mail starts gathered into the daily summary rather than sent as it
    /// happens, for somebody who has never touched their settings. One category does: a watched
    /// cave's map may be updated by every build a club pushes, and a message per publication would
    /// teach a watcher to switch the category off. The inbox still shows each one as it happens.
    /// </summary>
    public static bool SummarisedByDefault(NotificationCategory category, NotificationChannelKind channel) =>
        category == NotificationCategory.MapUpdated
        && NotificationChannelKinds.CanDefer(channel)
        && !IsAlwaysImmediate(category);

    /// <summary>
    /// Whether the user may switch a category off. Some may not: a security alert warns the owner
    /// that their own account is being taken over, and whoever is doing it may hold a live
    /// session — so a category with a safety argument behind it stays on wherever it can reach
    /// without somebody being billed per message for it. A channel that charges is exempt from
    /// that override and starts off, because forcing one on would be reading a number confirmed
    /// for sign-in as an agreement to be texted.
    /// </summary>
    /// <remarks>
    /// Two categories may not be, and each is here for its own reason rather than by family
    /// resemblance. <see cref="NotificationCategory.SecurityAlerts"/>: an attacker holding a live
    /// session could otherwise silence the warning that the account is being taken over.
    /// <see cref="NotificationCategory.TripCallout"/>: the message exists to be heard when nobody
    /// is answering, and a muted overdue alarm is indistinguishable from a party that came back.
    /// Every other category is the user's own choice, and a third exception is a decision somebody
    /// has to take rather than something a new category may quietly help itself to.
    /// </remarks>
    public static bool IsUserConfigurable(NotificationCategory category) =>
        category is not (NotificationCategory.SecurityAlerts or NotificationCategory.TripCallout);

    /// <summary>
    /// Whether a category refuses to be held back for a summary. The same categories nobody may
    /// switch off, for the same reason: a warning that arrives tomorrow morning is not a warning.
    /// </summary>
    /// <remarks>
    /// The same two, for the same two reasons, and deliberately the same list: a category nobody
    /// may switch off but which a daily summary may hold until morning has been switched off in
    /// all but name. For the callout that is the whole failure — an alarm raised at ten at night
    /// and delivered with the next digest arrives after the night somebody spent underground.
    /// </remarks>
    public static bool IsAlwaysImmediate(NotificationCategory category) =>
        category is NotificationCategory.SecurityAlerts or NotificationCategory.TripCallout;

    private const NotificationChannelKind InboxAndMail =
        NotificationChannelKind.InApp | NotificationChannelKind.Email;
}

/// <summary>
/// A user's choice for one notification category on one channel. Unique per
/// (UserId, Category, Channel), which is the whole of what makes the matrix a matrix.
/// </summary>
public class UserNotificationPreference : ITimestamped
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public NotificationCategory Category { get; set; }

    /// <summary>Exactly one channel — never a set, whatever the flags type allows.</summary>
    public NotificationChannelKind Channel { get; set; }

    public NotificationChannelChoice Choice { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
