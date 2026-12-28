// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Api.Common;
using SilexGis.Domain.Map;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Activity;

namespace SilexGis.Api.Features.Admin;

/// <summary>
/// The mail settings as the admin page sees them — everything except the password, which is
/// replaced by whether one is stored. A secret that has been saved is never sent back out, so it
/// cannot be read off the wire or out of a browser's memory by anyone who reaches the page.
/// </summary>
public sealed record MailSettingsDto(
    bool Enabled,
    string Host,
    int Port,
    MailTransportSecurity Security,
    string? Username,
    bool HasPassword,
    string FromAddress,
    string FromName,
    string? ReplyTo,
    int TimeoutSeconds,
    bool AcceptInvalidCertificate);

/// <summary>
/// A mail settings save. <see cref="Password"/> follows the rule a write-only secret needs:
/// null leaves the stored one alone (the page never had it to send back), and an empty string
/// clears it — which is how an operator moves to a relay that wants no authentication.
/// </summary>
[EveryValueRequired]
public sealed record MailSettingsWriteRequest(
    bool Enabled,
    string Host,
    int Port,
    MailTransportSecurity Security,
    string? Username,
    string? Password,
    string FromAddress,
    string FromName,
    string? ReplyTo,
    int TimeoutSeconds,
    bool AcceptInvalidCertificate);

public sealed record SmsSettingsDto(
    bool Enabled,
    string Url,
    string Method,
    string ContentType,
    string BodyTemplate,
    IReadOnlyList<string> HeaderNames,
    bool HasAuthHeader,
    string? From,
    int TimeoutSeconds);

/// <summary>
/// An SMS gateway save. <see cref="AuthHeader"/> and <see cref="Headers"/> are write-only and
/// follow the rule of the mail password: null leaves what is stored alone, an empty value clears
/// it. The headers are replaced as a whole, because a page that is shown only their names cannot
/// say what the others should go on being.
/// </summary>
[EveryValueRequired]
public sealed record SmsSettingsWriteRequest(
    bool Enabled,
    string Url,
    string Method,
    string ContentType,
    string BodyTemplate,
    IReadOnlyDictionary<string, string>? Headers,
    string? AuthHeader,
    string? From,
    int TimeoutSeconds);

[EveryValueRequired]
public sealed record SecuritySettingsDto(
    bool RequireConfirmedEmail,
    bool SendConfirmationOnRegistration,
    bool AuthenticatorTwoFactorEnabled,
    bool EmailTwoFactorEnabled,
    bool SmsTwoFactorEnabled,
    int TwoFactorCodeLifetimeMinutes,
    int TwoFactorResendIntervalSeconds);

/// <summary>
/// What an account is given when it is made: the short names of the permission groups it joins,
/// besides All Users, which every account is in. Names rather than ids, because the deployment's
/// own configuration writes the same list and an id means nothing in a compose file.
/// </summary>
[EveryValueRequired]
public sealed record NewAccountSettingsDto(IReadOnlyList<string> DefaultPermissionGroups);

/// <summary>
/// What the installation gives away about a protected position's surroundings, whether it
/// lets an account subscribe to its own calendar from outside, whether photo files keep the
/// location data written into them when they are handed to a reader who may have it, whether such
/// a reader still gets the files no copy without the location can be made of while they do not,
/// and whether a phone is told the size and hash of a copy without the location.
/// </summary>
[EveryValueRequired]
public sealed record ProtectionSettingsDto(
    bool RevealProtectedAssociations,
    bool CalendarFeedEnabled,
    bool KeepLocationInPhotoFiles,
    bool ServeUnstrippableOriginalsToLocationReaders,
    bool DescribeLocationFreeCopies);

/// <summary>
/// Everything the installation-settings page needs in one read, including whether each channel is
/// actually working — a page that only echoed the saved values could show a fully configured mail
/// server that has never delivered anything. <c>Notices</c> carries stable codes for what a save
/// did beyond what was asked — a stored secret dropped because its server moved — and is empty on
/// a read.
/// </summary>
public sealed record AdminSettingsDto(
    MailSettingsDto Mail,
    SmsSettingsDto Sms,
    SecuritySettingsDto Security,
    ProtectionSettingsDto Protection,
    ImportSettingsDto Import,
    InterfaceSettingsDto Interface,
    NotificationSettingsDto Notifications,
    AnnouncementSettingsDto Announcements,
    PhotoLibrarySuspensionDto PhotoLibraries,
    SyncSettingsDto Sync,
    SurveyUploadSettingsDto SurveyUploads,
    TestDataSettingsDto TestData,
    MapSymbolSettingsDto MapSymbols,
    ActivityLogSettingsDto ActivityLog,
    RepositoryBuildSettingsDto RepositoryBuilds,
    RepositoryBuildLimitsDto RepositoryBuildLimits,
    KarstAnalysisSettingsDto KarstAnalyses,
    NewAccountSettingsDto NewAccounts,
    bool MailConfigured,
    bool SmsConfigured,
    IReadOnlyList<string> Notices,
    IReadOnlyList<string> UnreadableSecrets,
    AdminSettingsSavedHereDto SavedHere,
    AdminSettingsVersionsDto Versions);

/// <summary>
/// Where the installation still uses a password published in the sample settings file: on its
/// database, and on which full administrators' accounts, by name. Never which password it is.
/// </summary>
public sealed record SamplePasswordsDto(bool Database, IReadOnlyList<string> Administrators);

/// <summary>
/// Which sections are saved in this installation. A saved section is in force whole, and what the
/// deployment's configuration says for it is not used; one that is not saved takes its values from
/// that configuration, and saving it copies them here as they stand.
/// </summary>
public sealed record AdminSettingsSavedHereDto(
    bool Mail,
    bool Sms,
    bool Security,
    bool Protection,
    bool Import,
    bool Interface,
    bool Notifications,
    bool Announcements,
    bool PhotoLibraries,
    bool Sync,
    bool SurveyUploads,
    bool TestData,
    bool MapSymbols,
    bool ActivityLog,
    bool RepositoryBuilds,
    bool RepositoryBuildLimits,
    bool KarstAnalyses,
    bool NewAccounts);

/// <summary>
/// The version of each section as this read shows it. A section is saved whole, so its save names
/// the version the form was filled from as <c>If-Match</c>, and a save made from a section
/// somebody else has saved over since is refused rather than putting their values back. Each is a
/// digest of the section exactly as answered here — secrets appear only as whether one is stored —
/// so it moves when, and only when, what the page shows of that section moves.
/// </summary>
public sealed record AdminSettingsVersionsDto(
    string Mail,
    string Sms,
    string Security,
    string Protection,
    string Import,
    string Interface,
    string Notifications,
    string Announcements,
    string PhotoLibraries,
    string Sync,
    string SurveyUploads,
    string TestData,
    string MapSymbols,
    string ActivityLog,
    string RepositoryBuilds,
    string RepositoryBuildLimits,
    string KarstAnalyses,
    string NewAccounts);

/// <summary>
/// What the installation has decided about surveys sent from a field device: whether a cave an
/// upload created takes that upload's first model as its shape.
/// </summary>
[EveryValueRequired]
public sealed record SurveyUploadSettingsDto(bool FirstModelOfCreatedCave);

/// <summary>
/// What the installation has decided about the builds of linked Therion repositories: whether every
/// commit is compiled and made a version, even one that changes nothing a build reads.
/// </summary>
[EveryValueRequired]
public sealed record RepositoryBuildSettingsDto(bool CompileEveryCommit);

/// <summary>
/// How much the builds of linked Therion repositories may keep: how many ended builds each repository
/// keeps, how many of its newest no limit removes, and the space one repository's builds and all
/// repositories' builds together may take, in bytes (zero for no limit).
/// </summary>
[EveryValueRequired]
public sealed record RepositoryBuildLimitsDto(int KeepRuns, int KeepNewestRuns, long ProjectStoreMaxBytes, long StoreMaxBytes);

/// <summary>
/// Who may ask for an analysis of a passage network, where the installation runs the karstnet
/// worker; without it nobody can.
/// </summary>
[EveryValueRequired]
public sealed record KarstAnalysisSettingsDto(KarstAnalysisRunBy RunBy);

/// <summary>
/// The test-data generator's switch. <paramref name="Enabled"/> is the administrators' half;
/// <paramref name="DeploymentAllows"/> is the deployment's (TestData:Allowed), which the page
/// shows and cannot change. The generator works only when both are true.
/// </summary>
public sealed record TestDataSettingsDto(bool Enabled, bool DeploymentAllows);

/// <summary>Switches the generator on or off for full administrators.</summary>
[EveryValueRequired]
public sealed record TestDataSettingsWriteRequest(bool Enabled);

/// <summary>
/// The markers cave entrances are drawn with on the map and in the 3D scene: one for an entrance
/// drawn where it was surveyed, one for an entrance drawn only approximately. Each is a symbol
/// file from the bundled set (<c>osm_cave.svg</c>) or a drawn shape with an optional colour
/// (<c>shape:cave</c>, <c>shape:triangle:d46b08</c>).
/// </summary>
/// <summary>
/// What the activity log keeps and for how long. Every switch is answered and saved explicitly;
/// <see cref="Profile"/> on an answer says which profile the switches equal, or <c>custom</c>, and
/// is ignored on a save — a profile is a way of setting the switches, not a value of its own.
/// </summary>
public sealed record ActivityLogSettingsDto(
    ActivityLogProfile Profile,
    bool SignIns,
    bool ChangingActions,
    bool Exports,
    bool RefusedAttempts,
    bool BackgroundJobs,
    bool BrowserErrors,
    bool PagesOpened,
    bool SensitiveReads,
    bool AnonymousVisits,
    bool SearchWords,
    bool NetworkAddress,
    bool BrowserDetails,
    bool AppVersion,
    bool SendToCollector,
    int KeepSignInsDays,
    int KeepActionsDays,
    int KeepExportsDays,
    int KeepJobsDays,
    int KeepErrorsDays,
    int KeepPagesDays,
    int KeepVisitsDays);

public sealed class ActivityLogSettingsDtoValidator : AbstractValidator<ActivityLogSettingsDto>
{
    public ActivityLogSettingsDtoValidator()
    {
        RuleFor(x => x.Profile).IsInEnum();
        foreach (var days in new System.Linq.Expressions.Expression<Func<ActivityLogSettingsDto, int>>[]
        {
            x => x.KeepSignInsDays, x => x.KeepActionsDays, x => x.KeepExportsDays, x => x.KeepJobsDays,
            x => x.KeepErrorsDays, x => x.KeepPagesDays, x => x.KeepVisitsDays,
        })
        {
            RuleFor(days).InclusiveBetween(ActivitySwitchSet.MinKeepDays, ActivitySwitchSet.MaxKeepDays);
        }
    }
}

public sealed record MapSymbolSettingsDto(string EntranceSymbol, string ApproximateEntranceSymbol);

public sealed class MapSymbolSettingsDtoValidator : AbstractValidator<MapSymbolSettingsDto>
{
    public MapSymbolSettingsDtoValidator()
    {
        const string Message =
            "The symbol is a file name from the bundled set, such as osm_cave.svg, or a drawn shape, such as shape:cave or shape:triangle:d46b08.";
        RuleFor(x => x.EntranceSymbol).Must(MapSymbol.IsValid).WithMessage(Message);
        RuleFor(x => x.ApproximateEntranceSymbol).Must(MapSymbol.IsValid).WithMessage(Message);
    }
}

public sealed class TestDataSettingsWriteRequestValidator : AbstractValidator<TestDataSettingsWriteRequest>
{
    public TestDataSettingsWriteRequestValidator() => RuleFor(x => x).NotNull();
}

/// <summary>
/// What the installation has decided about the mobile contract: whether phones get the people
/// directory and whom it lists, whether a phone trip that does not match cleanly is still made a
/// trip, and how long waiting file bytes are kept.
/// </summary>
[EveryValueRequired]
public sealed record SyncSettingsDto(
    bool PeopleDirectoryEnabled,
    PeopleDirectoryScope PeopleDirectoryScope,
    bool ConvertTripsWithProblems,
    int StagedUploadRetentionDays,
    int RejectedHeldBytesRetentionDays);

/// <summary>
/// Which neighbouring photo libraries this installation has stopped using for now.
/// </summary>
/// <remarks>
/// <para>
/// <b>Stopping only.</b> Whether this installation has a photo library at all is settled by the
/// deployment — an address and a credential were supplied for it, or they were not — and nothing
/// here can supply either. What these two switches do is stop the application talking to a library
/// it already has, and let it start again. There is deliberately no value here that turns a library
/// on: an installation that was never given one has nothing to turn on, and a screen claiming
/// otherwise would produce a state ("on", pointed at nothing) that nobody could act on. A later
/// reader tempted to make this a symmetric enable/disable pair is changing the design.
/// </para>
/// <para>
/// Both values are carried on every save, because saving replaces the whole stored section: a form
/// posting one library's switch alone would release the other library's brake as a side effect.
/// </para>
/// <para>
/// Suspending changes nothing on the far side. The library goes on running at its own address, goes
/// on indexing what it holds, and goes on serving whoever can sign into it directly. Stopping the
/// library itself is the deployment's job, and this application is deliberately given no way to
/// start or stop the containers beside it.
/// </para>
/// </remarks>
[EveryValueRequired]
public sealed record PhotoLibrarySuspensionDto(bool ImmichSuspended, bool PhotoPrismSuspended);

/// <summary>
/// Nothing to reject: the section is two switches, and all four positions are valid installation
/// policy — including a brake left on a library nobody has configured, which is inert rather than
/// wrong. The validator exists so the route is validated like every other one rather than being
/// the single exception somebody later has to explain.
/// </summary>
public sealed class PhotoLibrarySuspensionDtoValidator : AbstractValidator<PhotoLibrarySuspensionDto>;

/// <summary>
/// How much the installation trusts a vector file to become registry objects on its own, and
/// how far the two importers look around a candidate by default.
/// </summary>
/// <param name="PhotoProximityRadiusMeters">
/// How far a photograph looks for objects already in the registry. Wider than the vector-file
/// default on purpose: a picture is taken from where the photographer stood, which is rarely
/// where the thing they photographed is.
/// </param>
/// <param name="PhotoClusterRadiusMeters">
/// How far apart two photographs can be and still be proposed as one place.
/// </param>
[EveryValueRequired]
public sealed record ImportSettingsDto(
    bool AllowCreateWithoutReview,
    double DuplicateRadiusMeters,
    double DuplicateNameSimilarity,
    double PhotoProximityRadiusMeters,
    double PhotoClusterRadiusMeters);

/// <summary>
/// The starting interface arrangement this installation publishes. The document is the client's
/// own preferences shape and is opaque here — the server stores it and never reads inside it.
/// </summary>
public sealed record InterfaceSettingsDto(string PanelDefaults);

/// <summary>
/// How long the installation keeps what it has told people.
/// </summary>
/// <param name="RetentionDays">
/// Days a notification is kept before it and the record of how it was sent are deleted. Read back
/// as the window actually in force, so a page never shows a number the pruner would refuse.
/// </param>
[EveryValueRequired]
public sealed record NotificationSettingsDto(int RetentionDays);

public sealed class NotificationSettingsDtoValidator : AbstractValidator<NotificationSettingsDto>
{
    /// <summary>
    /// Ten years. Long enough for any installation that wants to keep its history, short enough
    /// that a mistyped year count is refused here rather than becoming a table nobody prunes.
    /// </summary>
    private const int MaxRetentionDays = 3650;

    public NotificationSettingsDtoValidator() =>
        // One is the shortest window with any meaning. Zero and below are refused rather than
        // quietly corrected, because a form that accepted "0" and kept a year would be lying to
        // the person who typed it — the pruner's own fallback exists for a mistyped environment
        // variable, which nobody is standing in front of.
        RuleFor(x => x.RetentionDays).InclusiveBetween(1, MaxRetentionDays);
}

/// <summary>What an announcement to a whole caving group may cost this installation.</summary>
/// <param name="PaidChannelsEnabled">
/// Whether an announcement may leave by a channel that charges for every message. Off unless
/// somebody here has said otherwise, and while it is off no such channel can be chosen, resolved
/// or written to at all — it is not a hidden option, it is an absent one.
/// </param>
/// <param name="DailyPaidMessageCap">
/// How much a day the installation will send before it refuses, counted in the pieces a carrier
/// splits a text message into and bills for rather than in messages — the same wording costs two
/// pieces in a language with diacritics where it costs one without them. Read back as the ceiling
/// actually in force, so a page never shows a number nothing would count against.
/// </param>
[EveryValueRequired]
public sealed record AnnouncementSettingsDto(bool PaidChannelsEnabled, int DailyPaidMessageCap);

public sealed class AnnouncementSettingsDtoValidator : AbstractValidator<AnnouncementSettingsDto>
{
    /// <summary>
    /// A thousand charged pieces in a day. Far past what any club's roster needs and near enough
    /// to a real invoice that a slipped digit is refused here rather than sent.
    /// </summary>
    private const int MaxDailyPaidMessageCap = 1000;

    public AnnouncementSettingsDtoValidator() =>
        // One is the smallest ceiling with any meaning. Zero is refused rather than read as
        // "send nothing", because the switch above already says that unambiguously, and a form
        // that accepted "0" and then kept a hundred would be lying to whoever typed it.
        RuleFor(x => x.DailyPaidMessageCap).InclusiveBetween(1, MaxDailyPaidMessageCap);
}

public sealed class InterfaceSettingsDtoValidator : AbstractValidator<InterfaceSettingsDto>
{
    /// <summary>Room for an arrangement several times over, but not for using this as storage.</summary>
    private const int MaxRawLength = 8000;

    public InterfaceSettingsDtoValidator()
    {
        RuleFor(x => x.PanelDefaults).NotNull().MaximumLength(MaxRawLength);
        RuleFor(x => x.PanelDefaults)
            .Must(BeAJsonObject)
            .WithMessage("The starting arrangement must be a JSON object.");
    }

    private static bool BeAJsonObject(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        try
        {
            return System.Text.Json.JsonDocument.Parse(value).RootElement.ValueKind
                == System.Text.Json.JsonValueKind.Object;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

/// <summary>A diagnostic send, to prove the channel works before anyone depends on it.</summary>
public sealed record TestMessageRequest(string Recipient);

public sealed record TestMessageResultDto(bool Sent, string? Error);

public sealed class MailSettingsWriteRequestValidator : AbstractValidator<MailSettingsWriteRequest>
{
    public MailSettingsWriteRequestValidator()
    {
        // Host and sender are only required once the channel is switched on: an operator must be
        // able to save a half-filled form and come back to it.
        RuleFor(x => x.Host).NotEmpty().MaximumLength(255).When(x => x.Enabled);
        RuleFor(x => x.FromAddress).NotEmpty().EmailAddress().MaximumLength(256).When(x => x.Enabled);
        RuleFor(x => x.FromAddress).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.FromAddress));
        RuleFor(x => x.ReplyTo).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.ReplyTo));
        RuleFor(x => x.Port).InclusiveBetween(1, 65535);
        RuleFor(x => x.FromName).MaximumLength(100);
        RuleFor(x => x.Username).MaximumLength(256);
        RuleFor(x => x.TimeoutSeconds).InclusiveBetween(1, 300);
    }
}

public sealed class SmsSettingsWriteRequestValidator : AbstractValidator<SmsSettingsWriteRequest>
{
    private static readonly string[] AllowedMethods = ["GET", "POST", "PUT"];

    public SmsSettingsWriteRequestValidator()
    {
        RuleFor(x => x.Url).NotEmpty().When(x => x.Enabled);
        RuleFor(x => x.Url)
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
            .WithMessage("Enter an absolute http or https URL.")
            .When(x => !string.IsNullOrWhiteSpace(x.Url));
        RuleFor(x => x.Method)
            .Must(method => AllowedMethods.Contains(method?.ToUpperInvariant()))
            .WithMessage("Use GET, POST or PUT.");
        RuleFor(x => x.ContentType).MaximumLength(100);
        RuleFor(x => x.BodyTemplate).MaximumLength(2000);
        RuleFor(x => x.From).MaximumLength(32);
        RuleFor(x => x.TimeoutSeconds).InclusiveBetween(1, 120);
        RuleFor(x => x.Headers)
            .Must(headers => headers is null || headers.Count <= 10)
            .WithMessage("At most ten extra headers.");
    }
}

public sealed class SecuritySettingsDtoValidator : AbstractValidator<SecuritySettingsDto>
{
    public SecuritySettingsDtoValidator()
    {
        RuleFor(x => x.TwoFactorCodeLifetimeMinutes).InclusiveBetween(1, 60);
        RuleFor(x => x.TwoFactorResendIntervalSeconds).InclusiveBetween(0, 600);
    }
}

public sealed class NewAccountSettingsDtoValidator : AbstractValidator<NewAccountSettingsDto>
{
    public const int MaxGroups = 50;

    public NewAccountSettingsDtoValidator()
    {
        RuleFor(x => x.DefaultPermissionGroups)
            .NotNull()
            .Must(slugs => slugs is null || slugs.Count <= MaxGroups)
            .WithMessage("At most fifty permission groups.");
        // The list is kept as one comma-separated line, so a comma inside a name would read back
        // as two names. No group's short name can hold one.
        RuleForEach(x => x.DefaultPermissionGroups)
            .NotEmpty()
            .MaximumLength(100)
            .Must(slug => slug is null || !slug.Contains(','))
            .WithMessage("A permission group's short name holds no comma.");
    }
}

/// <summary>
/// Nothing to reject: the section is a set of switches, and every position of each is valid
/// installation policy. The validator exists so the route is validated like every other one
/// rather than being the single exception someone later has to explain.
/// </summary>
public sealed class ProtectionSettingsDtoValidator : AbstractValidator<ProtectionSettingsDto>;

public sealed class ImportSettingsDtoValidator : AbstractValidator<ImportSettingsDto>
{
    public ImportSettingsDtoValidator()
    {
        // The radius bounds a proximity read that runs per page of candidates; the similarity
        // is a ratio and only means anything between the two ends of one.
        RuleFor(x => x.DuplicateRadiusMeters).InclusiveBetween(0, Domain.Import.ImportOptions.MaxDuplicateRadiusMeters);
        RuleFor(x => x.DuplicateNameSimilarity).InclusiveBetween(0, 1);
        RuleFor(x => x.PhotoProximityRadiusMeters)
            .InclusiveBetween(0, Domain.Import.PhotoImportOptions.MaxProximityRadiusMeters);
        RuleFor(x => x.PhotoClusterRadiusMeters)
            .InclusiveBetween(0, Domain.Import.PhotoImportOptions.MaxClusterRadiusMeters);
    }
}

public sealed class SyncSettingsDtoValidator : AbstractValidator<SyncSettingsDto>
{
    /// <summary>
    /// A year at most: these keep bytes nobody has decided about, and a window longer than that is
    /// storage nobody is watching rather than a grace period.
    /// </summary>
    public const int MaxRetentionDays = 365;

    public SyncSettingsDtoValidator()
    {
        RuleFor(x => x.PeopleDirectoryScope).IsInEnum();
        RuleFor(x => x.StagedUploadRetentionDays).InclusiveBetween(1, MaxRetentionDays);
        RuleFor(x => x.RejectedHeldBytesRetentionDays).InclusiveBetween(1, MaxRetentionDays);
    }
}

public sealed class SurveyUploadSettingsDtoValidator : AbstractValidator<SurveyUploadSettingsDto>
{
    // One switch, and either value is a valid decision; the validator exists so the route is
    // validated like every other settings section.
    public SurveyUploadSettingsDtoValidator() => RuleFor(x => x).NotNull();
}

public sealed class KarstAnalysisSettingsDtoValidator : AbstractValidator<KarstAnalysisSettingsDto>
{
    public KarstAnalysisSettingsDtoValidator() => RuleFor(x => x.RunBy).IsInEnum();
}

public sealed class RepositoryBuildSettingsDtoValidator : AbstractValidator<RepositoryBuildSettingsDto>
{
    // One switch, and either value is a valid decision; the validator exists so the route is
    // validated like every other settings section.
    public RepositoryBuildSettingsDtoValidator() => RuleFor(x => x).NotNull();
}

public sealed class RepositoryBuildLimitsDtoValidator : AbstractValidator<RepositoryBuildLimitsDto>
{
    /// <summary>
    /// The smallest space limit accepted, other than none: 64 MB. A limit below one build's own
    /// snapshot would refuse every build of a repository, which is not a limit but a switch that
    /// does not say so.
    /// </summary>
    public const long MinStoreBytes = 64L * 1024 * 1024;

    /// <summary>The largest space limit accepted: 100 TB, past any disk the store sits on.</summary>
    public const long MaxStoreBytes = 100L * 1024 * 1024 * 1024 * 1024;

    public RepositoryBuildLimitsDtoValidator()
    {
        // Values outside these are refused rather than quietly held inside them: a form that
        // accepted "0" newest builds and kept three would be lying to the person who typed it.
        RuleFor(x => x.KeepNewestRuns)
            .InclusiveBetween(RepositoryBuildLimitSettings.MinKeepNewestRuns, RepositoryBuildLimitSettings.MaxKeepNewestRuns);
        RuleFor(x => x.KeepRuns)
            .InclusiveBetween(RepositoryBuildLimitSettings.MinKeepNewestRuns, RepositoryBuildLimitSettings.MaxKeepRuns)
            .GreaterThanOrEqualTo(x => x.KeepNewestRuns)
            .WithMessage("Keep at least as many builds as the newest builds always kept.");
        RuleFor(x => x.ProjectStoreMaxBytes)
            .Must(BeNoneOrInRange)
            .WithMessage("A repository's space limit is 0 for none, or between 64 MB and 100 TB.");
        RuleFor(x => x.StoreMaxBytes)
            .Must(BeNoneOrInRange)
            .WithMessage("The space limit for all repositories is 0 for none, or between 64 MB and 100 TB.");
    }

    private static bool BeNoneOrInRange(long bytes) => bytes == 0 || bytes is >= MinStoreBytes and <= MaxStoreBytes;
}

public sealed class TestMessageRequestValidator : AbstractValidator<TestMessageRequest>
{
    public TestMessageRequestValidator() => RuleFor(x => x.Recipient).NotEmpty().MaximumLength(256);
}
