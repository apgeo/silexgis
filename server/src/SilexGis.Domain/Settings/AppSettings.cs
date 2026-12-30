// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Domain.PhotoLibraries;

namespace SilexGis.Domain.Settings;

/// <summary>How the SMTP conversation is secured.</summary>
public enum MailTransportSecurity : short
{
    /// <summary>Upgrade with STARTTLS when the server offers it; used unless told otherwise.</summary>
    Auto = 0,

    /// <summary>Plain text. Only sensible for a relay on the same host or a trusted network.</summary>
    None = 1,

    /// <summary>Connect in the clear and require the STARTTLS upgrade (typically port 587).</summary>
    StartTls = 2,

    /// <summary>TLS from the first byte (typically port 465).</summary>
    SslOnConnect = 3,
}

/// <summary>
/// Where mail goes. Blank host means no mail server: the application still works, and everything
/// that would have been sent is written to the log for the operator to pick up.
/// </summary>
public sealed record MailSettings
{
    public bool Enabled { get; init; }

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 587;

    public MailTransportSecurity Security { get; init; } = MailTransportSecurity.Auto;

    public string? Username { get; init; }

    /// <summary>Secret: accepted on write, never returned by the API.</summary>
    public string? Password { get; init; }

    public string FromAddress { get; init; } = string.Empty;

    public string FromName { get; init; } = "SilexGIS";

    /// <summary>Where replies should go, when that is not the sending address.</summary>
    public string? ReplyTo { get; init; }

    public int TimeoutSeconds { get; init; } = 30;

    /// <summary>
    /// Accept a certificate that does not validate. Needed by installations relaying through an
    /// internal server with a self-signed certificate; off by default because it removes the only
    /// protection against someone intercepting the credentials below.
    /// </summary>
    public bool AcceptInvalidCertificate { get; init; }

    /// <summary>Usable only when switched on and pointed at a host with a sender address.</summary>
    public bool IsUsable =>
        Enabled && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress) && Port > 0;
}

/// <summary>
/// How text messages leave the building. Deliberately a description of an HTTP request rather
/// than a named vendor: every SMS gateway worth using accepts one, and an installation in a
/// country the big providers ignore can still point this at a local one.
/// </summary>
public sealed record SmsSettings
{
    public bool Enabled { get; init; }

    /// <summary>Gateway endpoint. May itself contain <c>{to}</c>, <c>{text}</c> and <c>{from}</c>.</summary>
    public string Url { get; init; } = string.Empty;

    public string Method { get; init; } = "POST";

    public string ContentType { get; init; } = "application/x-www-form-urlencoded";

    /// <summary>
    /// Request body with <c>{to}</c>, <c>{text}</c> and <c>{from}</c> substituted in. Values are
    /// escaped for the content type, so a message containing an ampersand or a quote cannot break
    /// the request apart.
    /// </summary>
    public string BodyTemplate { get; init; } = "To={to}&From={from}&Body={text}";

    /// <summary>Extra headers sent with every request (API keys that are not an Authorization).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Secret: the whole <c>Authorization</c> value. Accepted on write, never returned.</summary>
    public string? AuthHeader { get; init; }

    /// <summary>Sender id or number, substituted as <c>{from}</c>.</summary>
    public string? From { get; init; }

    public int TimeoutSeconds { get; init; } = 15;

    public bool IsUsable => Enabled && !string.IsNullOrWhiteSpace(Url);
}

/// <summary>Sign-in policy an administrator can change without redeploying.</summary>
public sealed record SecuritySettings
{
    /// <summary>
    /// Refuse sign-in until the address is confirmed. Inert while no mail server is configured —
    /// switching it on with no way to send the confirmation would lock out the whole installation,
    /// which is exactly the mistake this guard exists to prevent.
    /// </summary>
    public bool RequireConfirmedEmail { get; init; }

    /// <summary>Send a confirmation message when an account is created.</summary>
    public bool SendConfirmationOnRegistration { get; init; } = true;

    public bool AuthenticatorTwoFactorEnabled { get; init; } = true;

    public bool EmailTwoFactorEnabled { get; init; } = true;

    /// <summary>
    /// Off by default. A texted code is the weakest of the three — it can be intercepted by
    /// persuading a mobile operator to move a number to a new SIM — so an installation opts in
    /// rather than inherits it.
    /// </summary>
    public bool SmsTwoFactorEnabled { get; init; }

    /// <summary>How long a delivered code stays valid.</summary>
    public int TwoFactorCodeLifetimeMinutes { get; init; } = 5;

    /// <summary>Gap enforced between two requests for a delivered code, in seconds.</summary>
    public int TwoFactorResendIntervalSeconds { get; init; } = 60;
}

/// <summary>How much of a protected position's surroundings an installation gives away.</summary>
public sealed record ProtectionSettings
{
    /// <summary>
    /// Show a caller without exact-location rights that a document is attached or linked to a
    /// position-protected feature. Off by default: naming the cave a report is about is a much
    /// smaller disclosure than where the cave is, but it is still one, and an installation should
    /// have to choose it rather than inherit it. Switching it on never reveals a position — the
    /// feature is authorised exactly as always, so following the association still yields the
    /// protected view — and it never opens the one pairing that would be a position: a document
    /// stamped with coordinates of its own stays unpaired with a protected feature either way.
    /// </summary>
    public bool RevealProtectedAssociations { get; init; }

    /// <summary>
    /// Let an account mint a subscription address for its own calendar — a URL a phone or a
    /// desktop calendar polls without signing in. Off by default: the address carries the
    /// account's whole claim and is pasted into third-party services that keep it for years, and
    /// an installation should have to choose that rather than inherit it. What a feed says is
    /// fixed whatever this setting is — the title, the days and a link back for each trip, camp
    /// and club date the account is on, and nothing else — so switching it on never discloses a
    /// position, a place, a participant or a description to anybody. Switching it off again
    /// stops every address already handed out, at the next poll.
    /// </summary>
    public bool CalendarFeedEnabled { get; init; }

    /// <summary>
    /// Hand the stored original of a photo — with the GPS fix and place names its camera or
    /// editor wrote into it — to a reader who may be told where it was taken. On by default.
    /// Switched off, every reader is handed the same full-size picture rewritten without its
    /// location data instead. Either way a reader who may not be told where a photo was taken
    /// gets that rewritten copy and never the stored file, and the position recorded beside a
    /// photo is governed by the location rules as always: this is only about what travels
    /// inside the file.
    /// </summary>
    public bool KeepLocationInPhotoFiles { get; init; } = true;

    /// <summary>
    /// While <see cref="KeepLocationInPhotoFiles"/> is off, still hand a video, a sound recording
    /// or a picture in a format this application cannot rewrite, as stored, to a reader who may
    /// be told where it was taken. Off by default, which means nobody gets such a file at all while
    /// the location switch is off — no copy without the location can be made of it. Switched on,
    /// the reader who may have the location gets the file; it changes nothing for a reader who may
    /// not, and nothing while the location switch is on.
    /// </summary>
    public bool ServeUnstrippableOriginalsToLocationReaders { get; init; }

    /// <summary>
    /// Tell a phone asking for the address of a photo it will receive without its location the
    /// size and SHA-256 of that copy, beside the address. Off by default: the copy is made the
    /// first time anybody asks for it, so saying how large it is means making it there and then,
    /// which makes an address request for many such photos slow. The catalogue a phone reads
    /// never gives these numbers for such a photo either way.
    /// </summary>
    public bool DescribeLocationFreeCopies { get; init; }
}

/// <summary>How much an installation trusts a vector file to become registry objects on its own.</summary>
public sealed record ImportSettings
{
    /// <summary>
    /// Let an importer skip the review and have the rules create objects directly.
    ///
    /// <para>
    /// Off, so a fresh installation always reviews. Rules are a guess about somebody's naming
    /// habits; the first import against a set nobody has tuned is exactly where that guess is
    /// worst, and the difference between a bad review and a bad auto-import is four hundred
    /// objects in the registry. Switching it on never widens *who* may create — the importer
    /// still needs the right to create features — it only removes the step in between.
    /// </para>
    /// </summary>
    public bool AllowCreateWithoutReview { get; init; }

    /// <summary>How far duplicate detection looks around a candidate by default, in metres.</summary>
    public double DuplicateRadiusMeters { get; init; } = 50;

    /// <summary>
    /// How alike two names must be, 0 to 1, before duplicate detection calls a nearby object the
    /// same thing rather than merely close to it.
    /// </summary>
    public double DuplicateNameSimilarity { get; init; } = 0.8;

    /// <summary>
    /// How far a photograph looks for objects already in the registry, in metres, before the
    /// reviewer changes it. Wider than the vector-file default on purpose: a picture is taken
    /// from where the photographer stood, which is rarely where the thing they photographed is.
    /// </summary>
    public double PhotoProximityRadiusMeters { get; init; } = PhotoImportOptions.DefaultProximityRadiusMeters;

    /// <summary>
    /// How far apart two photographs can be, in metres, and still be proposed as one place.
    /// </summary>
    public double PhotoClusterRadiusMeters { get; init; } = PhotoImportOptions.DefaultClusterRadiusMeters;
}

/// <summary>
/// Section names under which the settings above are stored, one JSON document each. Keys are a
/// schema contract — renaming one abandons the operator's saved configuration.
/// </summary>
/// <summary>
/// How the installation's interface starts out for somebody who has not arranged it themselves.
/// </summary>
/// <remarks>
/// <para>
/// A <em>default</em>, not a policy. It fills in what a person has not chosen and never overrides
/// what they have — an administrator setting a starting arrangement is saying "this is a sensible
/// place to begin", not "everyone's screen now looks like this". The two need different storage and
/// converting one into the other later is painful, so which one this is has to be decided here.
/// </para>
/// <para>
/// The document is opaque to the server, exactly as a person's own preferences are: the client owns
/// the key schema and nothing here reads or branches on it. Anything the server must understand
/// belongs in a typed setting beside this one instead.
/// </para>
/// </remarks>
public sealed record InterfaceSettings
{
    /// <summary>
    /// The starting panel arrangement, as the client's own preferences document. Empty means the
    /// installation has published nothing and the built-in defaults apply.
    /// </summary>
    public string PanelDefaults { get; init; } = "{}";
}

/// <summary>
/// How long the installation keeps what it has told people.
/// </summary>
/// <remarks>
/// <para>
/// The only notification key an administrator edits. The rest of the deployment's notification
/// configuration — how often the sender wakes, when the daily summary goes out, which house time
/// zone quiet hours fall back to — describes the process rather than the installation's policy, so
/// it stays where the deployment sets it and is read straight from configuration. Because this
/// section declares one value and nothing else, saving it can never quietly reset a key somebody
/// set in the environment: the others are not in it to be lost.
/// </para>
/// </remarks>
public sealed record NotificationSettings
{
    /// <summary>
    /// The default window, in days. A year, because the window is what an inbox may still show
    /// rather than how long an outbound copy is worth retrying, and somebody coming back after a
    /// long absence should still find what happened while they were away.
    /// </summary>
    public const int DefaultRetentionDays = 365;

    /// <summary>
    /// How long a notification is kept before it and the record of how it was sent are deleted.
    /// </summary>
    /// <remarks>
    /// A value at or below zero would empty the table on the next pass, so it is refused in favour
    /// of the default wherever it comes from: a mistyped environment variable and a mistyped form
    /// field must both fail the same way, and there is no legitimate reading of "keep for nothing".
    /// </remarks>
    public int RetentionDays { get; init; } = DefaultRetentionDays;

    /// <summary>The window to actually prune by, with a nonsensical one refused.</summary>
    public int EffectiveRetentionDays => RetentionDays > 0 ? RetentionDays : DefaultRetentionDays;
}

/// <summary>
/// What an announcement to a whole caving group is allowed to cost.
/// </summary>
/// <remarks>
/// <para>
/// Its own section rather than another key on the notification one, because saving a section
/// replaces the whole stored document: a form that posts only the retention window would reset
/// anything sharing that document back to its default, and a switch that quietly turns itself off
/// when somebody edits an unrelated field is worse than no switch.
/// </para>
/// <para>
/// Both values exist for the same reason. An announcement is the one message this application
/// sends on purpose to a roster, and the transports worth having for it charge per message, so the
/// installation says whether it is willing to pay at all and then how much in a day.
/// </para>
/// </remarks>
public sealed record AnnouncementSettings
{
    /// <summary>
    /// How much a day the installation is willing to spend before it refuses, in the pieces a
    /// carrier splits a text message into and bills for. A hundred: enough for one announcement
    /// to a large club and something left over, small enough that a mistake costs a noticeable
    /// amount rather than a bill. An installation that means to spend more raises it; one that
    /// does not should not discover the default by being invoiced. Note that it buys fewer
    /// messages where the wording carries diacritics, because one character outside the narrow
    /// alphabet re-encodes a whole message into pieces less than half the size.
    /// </summary>
    public const int DefaultDailyPaidMessageCap = 100;

    /// <summary>
    /// Whether an announcement may leave by a channel that charges for every message. <b>Off, so
    /// an installation opts into spending money rather than inheriting it.</b> While it is off the
    /// paid channels are not merely hidden: they are masked out of what the category can use at
    /// all, so no preference for one can be stored, none can be resolved, and no outbound copy on
    /// one can be created. It does not speak for the overdue-party alarm, which neither waits for
    /// this answer nor counts against the ceiling below.
    /// </summary>
    public bool PaidChannelsEnabled { get; init; }

    /// <summary>How many charged message pieces a day this installation will send.</summary>
    /// <remarks>
    /// Zero and below are refused in favour of the default rather than read as "send nothing",
    /// because a mistyped environment variable and a mistyped form field must fail the same way,
    /// and the switch above already says "nothing" unambiguously. Switching the paid channels off
    /// is how an installation spends nothing; a cap of zero is somebody's slip.
    /// </remarks>
    public int DailyPaidMessageCap { get; init; } = DefaultDailyPaidMessageCap;

    /// <summary>The ceiling to actually count against, with a nonsensical one refused.</summary>
    public int EffectiveDailyPaidMessageCap =>
        DailyPaidMessageCap > 0 ? DailyPaidMessageCap : DefaultDailyPaidMessageCap;

    /// <summary>
    /// The paid channels this installation has agreed to, as a set to intersect into what a
    /// category may use. Empty while the switch is off, which is what makes "off" structural.
    /// </summary>
    public NotificationChannelKind PaidChannelsAllowed =>
        PaidChannelsEnabled ? NotificationChannelKinds.Paid : NotificationChannelKind.None;
}

/// <summary>
/// Whether this installation is currently using each neighbouring photo library it has been given.
/// </summary>
/// <remarks>
/// <para>
/// <b>A brake, and deliberately only a brake.</b> Configuration decides whether this installation
/// knows about a photo library at all: the deployment supplies an address and a credential, or it
/// does not. What is stored here can only stop the application using one it already knows about,
/// and let it start again afterwards. There is no value in this section that brings a library into
/// existence, and the asymmetry is the design rather than an omission — a screen that could switch
/// a library "on" would be claiming an address nobody supplied and a container nobody started, and
/// the state it produced ("on", pointed at nothing) is one no operator could act on. Anyone
/// tempted to make this a symmetric toggle is changing the design, not tidying it.
/// </para>
/// <para>
/// The reason it exists at all is that stopping has to be quick. A library misbehaving, a
/// credential about to be replaced, an operator working on the machine it runs on — every one of
/// those wants the application to stop talking to it now, and until this existed the only way was
/// to edit the deployment's configuration and restart. It is per library, because the reason to
/// stop one is rarely a reason to stop the other.
/// </para>
/// <para>
/// Suspending changes nothing on the other side. The library goes on running, goes on indexing and
/// goes on serving its own accounts at its own address; what stops is this application asking it
/// anything. Stopping the library itself is the deployment's job and is not something this
/// application is given any way to do.
/// </para>
/// </remarks>
public sealed record PhotoLibrarySuspensionSettings
{
    /// <summary>Whether the neighbouring Immich instance is currently not to be used.</summary>
    public bool ImmichSuspended { get; init; }

    /// <summary>Whether the neighbouring PhotoPrism instance is currently not to be used.</summary>
    public bool PhotoPrismSuspended { get; init; }

    /// <summary>
    /// Every library stopped, which is what an unreadable stored decision has to mean.
    /// </summary>
    /// <remarks>
    /// A brake whose stored position cannot be read has to resolve to <em>on</em>. The values here
    /// are never a deployment default — they exist only because somebody opened the settings and
    /// decided something — so a row that will not deserialise is a decision that was taken and has
    /// been lost, and the only reading of it that cannot do harm is the one that keeps the
    /// application quiet. Resolving it the other way would resume talking to a library an operator
    /// stopped, during the incident they stopped it for, leaving nothing but a log line. An
    /// administrator recovers by saving the section again, which replaces the row that could not be
    /// read.
    /// </remarks>
    public static PhotoLibrarySuspensionSettings EverythingStopped { get; } = new()
    {
        ImmichSuspended = true,
        PhotoPrismSuspended = true,
    };

    /// <summary>Whether this installation has stopped using one library.</summary>
    /// <remarks>
    /// A product this record has no switch for is not stopped. Nothing has been decided about it —
    /// the switch is added together with the product, and until it is there is nothing to read —
    /// and the alternative of failing here would turn adding a third product into a failure of the
    /// one surface that exists to tell "nobody connected one" from "did not answer" and from
    /// "stopped", at exactly the moment somebody is adding one and needs it. The cost is that such
    /// a product cannot be braked until its switch lands, which is visible and fixable; a status
    /// route answering 500 for every library including the working ones is neither.
    /// </remarks>
    public bool IsSuspended(PhotoLibrarySource source) => source switch
    {
        PhotoLibrarySource.Immich => ImmichSuspended,
        PhotoLibrarySource.PhotoPrism => PhotoPrismSuspended,
        _ => false,
    };
}

/// <summary>Who the phone's people directory lists.</summary>
public enum PeopleDirectoryScope
{
    /// <summary>
    /// The cavers in any caving group the caller belongs to, and the caller's own caver: the people
    /// somebody on a trip is likely to be out with, and nobody the club has no business showing them.
    /// </summary>
    MyGroups = 0,

    /// <summary>Every caver on the roster.</summary>
    Everyone = 1,
}

/// <summary>
/// What an installation has decided about the mobile contract. The ceilings of a single exchange
/// (page sizes, how many items an upload may carry) are deployment limits bound from the
/// environment and are not here; this section holds the choices an administrator makes while the
/// application runs.
/// </summary>
public sealed record SyncSettings
{
    /// <summary>
    /// Whether a phone may read the people directory — the names it offers when a phone user is
    /// matched to a caver — and send its own users' links to cavers. Off, the directory answers that
    /// the part is switched off and is not announced among the served parts.
    /// </summary>
    public bool PeopleDirectoryEnabled { get; init; } = true;

    /// <summary>Who the people directory lists.</summary>
    public PeopleDirectoryScope PeopleDirectoryScope { get; init; } = PeopleDirectoryScope.MyGroups;

    /// <summary>
    /// Whether a trip recorded on a phone is still turned into a trip when its places or its people
    /// do not match unambiguously — marked as needing somebody's attention — rather than left as a
    /// recording.
    /// </summary>
    public bool ConvertTripsWithProblems { get; init; } = true;

    /// <summary>How many days file bytes a phone sent ahead of the upload that uses them are kept waiting for it.</summary>
    public int StagedUploadRetentionDays { get; init; } = 7;

    /// <summary>How many days the file bytes of a held change that a reviewer rejected are kept before they go.</summary>
    public int RejectedHeldBytesRetentionDays { get; init; } = 30;
}

/// <summary>
/// What an administrator decides, while the application runs, about surveys sent from a field
/// device. The limits of a single upload (file sizes, counts, how long an upload waits) are
/// deployment limits bound from the environment and are not here.
/// </summary>
public sealed record SurveyUploadSettings
{
    /// <summary>
    /// Whether a cave the upload itself created takes that upload's first model as its shape: the
    /// model becomes the cave's current one and its extracted centreline the cave's default. Only
    /// while the cave has no other model of the same kind and no other centreline — an upload never
    /// takes the mark from something a person chose. Off, every upload model waits for somebody to
    /// choose it on the web.
    /// </summary>
    public bool FirstModelOfCreatedCave { get; init; } = true;
}

/// <summary>
/// What an administrator decides, while the application runs, about the builds of linked Therion
/// repositories.
/// </summary>
public sealed record RepositoryBuildSettings
{
    /// <summary>
    /// Whether every commit of a linked repository is compiled and made a new version of its survey,
    /// even a commit that changes nothing the build reads. Off, a commit that changes only files no
    /// build reads — a README, a photo, a document beside the survey — reuses the version an earlier
    /// commit made. On is for repositories whose survey a program outside Therion changes in ways the
    /// build's reading cannot see; a link can also ask for it by itself.
    /// </summary>
    public bool CompileEveryCommit { get; init; }
}

/// <summary>
/// How much the builds of linked Therion repositories may keep: how many ended builds, and how much
/// space their stored files may take, per repository and for all of them together. An
/// administrator changes these while the application runs; the deployment's values under
/// <c>Pipeline</c> are the starting point for an installation that never saves them.
/// </summary>
/// <remarks>
/// <para>
/// Space is counted over the distinct stored files the builds' rows name, not over the disk: a file
/// two builds name counts once, and a file no build names any more stops counting at once although
/// it stays on the disk until the collector's grace has passed.
/// </para>
/// <para>
/// Its own section rather than more members on <see cref="RepositoryBuildSettings"/>, because saving
/// a section replaces the whole stored document: a row saved before these existed would otherwise
/// read them as the record's own defaults instead of the deployment's values.
/// </para>
/// </remarks>
public sealed record RepositoryBuildLimitSettings
{
    /// <summary>The fewest of a repository's newest ended builds that every limit keeps.</summary>
    public const int MinKeepNewestRuns = 1;

    /// <summary>The most of a repository's newest ended builds that may be put out of every limit's reach.</summary>
    public const int MaxKeepNewestRuns = 20;

    /// <summary>The most ended builds a repository may be told to keep.</summary>
    public const int MaxKeepRuns = 1000;

    private const long GiB = 1024L * 1024 * 1024;

    /// <summary>
    /// How many ended builds each repository keeps; the daily clean-up removes older ones with their
    /// steps, logs and stored files. Never fewer than <see cref="KeepNewestRuns"/>.
    /// </summary>
    public int KeepRuns { get; init; } = 50;

    /// <summary>
    /// How many of a repository's newest ended builds no limit removes, one to twenty. A repository
    /// whose newest builds alone are over its space limit stops building and says why.
    /// </summary>
    public int KeepNewestRuns { get; init; } = 3;

    /// <summary>
    /// The most space one repository's builds may take, in bytes; zero or less for no limit. Checked
    /// before a build starts: older builds are removed to make room, and a build is refused only when
    /// that is not enough.
    /// </summary>
    public long ProjectStoreMaxBytes { get; init; } = 5 * GiB;

    /// <summary>
    /// The most space all repositories' builds together may take, in bytes; zero or less for no
    /// limit. Administrators are warned as it fills, at the installation's storage thresholds.
    /// </summary>
    public long StoreMaxBytes { get; init; } = 20 * GiB;

    /// <summary><see cref="KeepNewestRuns"/>, held to one to twenty.</summary>
    public int EffectiveKeepNewestRuns => Math.Clamp(KeepNewestRuns, MinKeepNewestRuns, MaxKeepNewestRuns);

    /// <summary><see cref="KeepRuns"/>, never fewer than the newest builds every limit keeps.</summary>
    public int EffectiveKeepRuns => Math.Max(KeepRuns, EffectiveKeepNewestRuns);

    /// <summary>The per-repository limit, or null for none.</summary>
    public long? EffectiveProjectStoreMaxBytes => ProjectStoreMaxBytes > 0 ? ProjectStoreMaxBytes : null;

    /// <summary>The limit for all repositories together, or null for none.</summary>
    public long? EffectiveStoreMaxBytes => StoreMaxBytes > 0 ? StoreMaxBytes : null;
}

/// <summary>
/// Whether the administrators' test-data generator is switched on. It works only where the
/// deployment also allows it (<c>TestData:Allowed</c>); this is the administrators' half of the
/// switch, on by default so that a deployment which allows the generator offers it at once.
/// </summary>
public sealed record TestDataSettings
{
    public bool Enabled { get; init; } = true;
}

/// <summary>Whose requests for a network analysis the karstnet worker is given.</summary>
public enum KarstAnalysisRunBy
{
    /// <summary>Whoever may edit the cave.</summary>
    CaveEditors = 0,

    /// <summary>Full administrators only.</summary>
    Administrators = 1,

    /// <summary>Whoever may read the cave.</summary>
    CaveReaders = 2,
}

/// <summary>
/// Who may ask the karstnet worker for an analysis of a cave's passage network. Results are read by
/// everyone who may read the cave whatever this says; it is about who may occupy the worker, which
/// does one thing at a time.
/// </summary>
public sealed record KarstAnalysisSettings
{
    public KarstAnalysisRunBy RunBy { get; init; } = KarstAnalysisRunBy.CaveEditors;
}

/// <summary>
/// How the installation draws its cave entrances on the map and in the 3D scene.
/// </summary>
/// <remarks>
/// Two references in the shape <see cref="Map.MapSymbol"/> describes: the marker of an entrance
/// drawn where it was surveyed, and the marker of one drawn only approximately (snapped to the
/// protection grid for a reader without exact view). Two choices rather than one with a variant,
/// because a symbol file cannot be recoloured and the reader still has to be able to tell the two
/// states apart. The server stores them and serves them with the map's configuration; it never
/// draws them. A value that is not a well-formed reference — an environment variable mistyped —
/// falls back to the default rather than reaching the client.
/// </remarks>
public sealed record MapSymbolSettings
{
    public string EntranceSymbol { get; init; } = Map.MapSymbol.DefaultEntrance;

    public string ApproximateEntranceSymbol { get; init; } = Map.MapSymbol.DefaultApproximateEntrance;

    /// <summary>This section with every malformed reference replaced by its default.</summary>
    public MapSymbolSettings Sanitised() => new()
    {
        EntranceSymbol = Map.MapSymbol.IsValid(EntranceSymbol) ? EntranceSymbol : Map.MapSymbol.DefaultEntrance,
        ApproximateEntranceSymbol = Map.MapSymbol.IsValid(ApproximateEntranceSymbol)
            ? ApproximateEntranceSymbol
            : Map.MapSymbol.DefaultApproximateEntrance,
    };
}

/// <summary>
/// What an account is given when it is made, however it is made: by registering itself, by a first
/// sign-in through an external provider, or by an administrator.
/// </summary>
public sealed record NewAccountSettings
{
    /// <summary>
    /// The permission groups a new account joins, as comma-separated short names (slugs). Empty is
    /// a complete answer: every account is an implicit member of All Users and holds the built-in
    /// rules. Written one way in the deployment's configuration and here, so both read alike.
    /// </summary>
    public string DefaultPermissionGroups { get; init; } = string.Empty;

    /// <summary>The short names, trimmed, lower-cased, each once, empties dropped.</summary>
    public IReadOnlyList<string> GroupSlugs() =>
        [.. DefaultPermissionGroups
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)];

    public static NewAccountSettings Joining(IEnumerable<string> slugs) =>
        new() { DefaultPermissionGroups = string.Join(',', slugs) };
}

public static class AppSettingSections
{
    /// <summary>
    /// The members of a section, by their stored (camelCase) name, whose value is a credential or
    /// may hold one. They are encrypted in the database, and the change history records that such a
    /// member changed and whether it is now set, never the value: neither a database dump nor the
    /// history is read only by people meant to hold the installation's mail password.
    /// </summary>
    /// <remarks>
    /// The gateway's address and body are here beside its two kinds of header because a gateway
    /// that offers no header takes its key in one of them.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> SecretMembers =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [Mail] = new HashSet<string>(StringComparer.Ordinal) { "password" },
            [Sms] = new HashSet<string>(StringComparer.Ordinal) { "authHeader", "headers", "url", "bodyTemplate" },
        };

    public const string Mail = "mail";

    public const string Sms = "sms";

    public const string Security = "security";

    public const string Protection = "protection";

    public const string Import = "import";

    public const string Interface = "interface";

    public const string Notifications = "notifications";

    public const string Announcements = "announcements";

    /// <summary>
    /// Which neighbouring photo libraries this installation has stopped using. Its own section
    /// rather than a key on another, because saving a section replaces the whole stored document
    /// and an unrelated form must not be able to release a brake somebody put on.
    /// </summary>
    public const string PhotoLibrarySuspension = "photoLibrarySuspension";

    /// <summary>What the installation has decided about the mobile contract.</summary>
    public const string Sync = "sync";

    /// <summary>
    /// Not a settings form: the slugs of the shipped permission groups this installation has
    /// already been given, as a JSON array. A group named here is never created again, so one an
    /// operator deleted stays deleted across restarts and updates.
    /// </summary>
    public const string SeededPermissionGroups = "seededPermissionGroups";

    /// <summary>
    /// Not a settings form: present once the shipped checklist has been created here, or the
    /// installation was already in use when that began to matter. Deleting the list leaves no row
    /// behind, so this is what tells putting it back from creating it on a fresh installation,
    /// the only time the shipped trip purposes are pointed at it.
    /// </summary>
    public const string ShippedChecklistGiven = "shippedChecklistGiven";

    /// <summary>What an account is given when it is made: the permission groups it joins.</summary>
    public const string NewAccounts = "newAccounts";

    /// <summary>What the installation has decided about surveys sent from a field device.</summary>
    public const string SurveyUploads = "surveyUploads";

    /// <summary>The administrators' half of the test-data generator's switch.</summary>
    public const string TestData = "testData";

    /// <summary>What the installation has decided about the builds of linked Therion repositories.</summary>
    public const string RepositoryBuilds = "repositoryBuilds";

    /// <summary>How many builds of linked Therion repositories are kept, and how much space they may take.</summary>
    public const string RepositoryBuildLimits = "repositoryBuildLimits";

    /// <summary>The markers entrances are drawn with.</summary>
    public const string MapSymbols = "mapSymbols";

    /// <summary>What the activity log keeps, and for how long.</summary>
    public const string ActivityLog = "activityLog";

    /// <summary>Who may ask for an analysis of a passage network.</summary>
    public const string KarstAnalyses = "karstAnalyses";

    public static IReadOnlyList<string> All { get; } =
        [Mail, Sms, Security, NewAccounts, Protection, Import, Interface, Notifications, Announcements, PhotoLibrarySuspension, Sync, SurveyUploads, TestData, MapSymbols, ActivityLog, RepositoryBuilds, RepositoryBuildLimits, KarstAnalyses];
}
