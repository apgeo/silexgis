// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Activity;

/// <summary>A named set of the activity log's switches. Stored as its number; append-only.</summary>
public enum ActivityLogProfile : short
{
    Off = 0,
    Basic = 1,
    Standard = 2,
    Full = 3,

    /// <summary>Switches set one by one; read as Off with each set switch on top.</summary>
    Custom = 4,
}

/// <summary>
/// What the activity log keeps, as an administrator set it or the deployment's configuration gave
/// it. A profile sets every switch; a switch given here overrides its profile's value.
/// </summary>
/// <remarks>
/// With a switch off nothing of that kind is collected — not collected and hidden. The change
/// history is not governed by any of this: history, restore and undo read it.
/// </remarks>
public sealed record ActivityLogSettings
{
    /// <summary>Basic for a new installation: what changes, who signed in, what was exported or refused.</summary>
    public ActivityLogProfile Profile { get; init; } = ActivityLogProfile.Basic;

    public bool? SignIns { get; init; }

    public bool? ChangingActions { get; init; }

    public bool? Exports { get; init; }

    public bool? RefusedAttempts { get; init; }

    public bool? BackgroundJobs { get; init; }

    public bool? BrowserErrors { get; init; }

    public bool? PagesOpened { get; init; }

    public bool? SensitiveReads { get; init; }

    public bool? AnonymousVisits { get; init; }

    public bool? SearchWords { get; init; }

    public bool? NetworkAddress { get; init; }

    public bool? BrowserDetails { get; init; }

    public bool? AppVersion { get; init; }

    /// <summary>Also hand each row to the telemetry collector. Never part of a profile.</summary>
    public bool? SendToCollector { get; init; }

    public int? KeepSignInsDays { get; init; }

    public int? KeepActionsDays { get; init; }

    public int? KeepExportsDays { get; init; }

    public int? KeepJobsDays { get; init; }

    public int? KeepErrorsDays { get; init; }

    public int? KeepPagesDays { get; init; }

    public int? KeepVisitsDays { get; init; }

    /// <summary>The switches in force: the profile's, with every switch given here on top.</summary>
    public ActivitySwitchSet Resolved()
    {
        var p = ActivitySwitchSet.Of(Profile);
        return new ActivitySwitchSet
        {
            SignIns = SignIns ?? p.SignIns,
            ChangingActions = ChangingActions ?? p.ChangingActions,
            Exports = Exports ?? p.Exports,
            RefusedAttempts = RefusedAttempts ?? p.RefusedAttempts,
            BackgroundJobs = BackgroundJobs ?? p.BackgroundJobs,
            BrowserErrors = BrowserErrors ?? p.BrowserErrors,
            PagesOpened = PagesOpened ?? p.PagesOpened,
            SensitiveReads = SensitiveReads ?? p.SensitiveReads,
            AnonymousVisits = AnonymousVisits ?? p.AnonymousVisits,
            SearchWords = SearchWords ?? p.SearchWords,
            NetworkAddress = NetworkAddress ?? p.NetworkAddress,
            BrowserDetails = BrowserDetails ?? p.BrowserDetails,
            AppVersion = AppVersion ?? p.AppVersion,
            SendToCollector = SendToCollector ?? false,
            KeepSignInsDays = Days(KeepSignInsDays),
            KeepActionsDays = Days(KeepActionsDays),
            KeepExportsDays = Days(KeepExportsDays),
            KeepJobsDays = Days(KeepJobsDays),
            KeepErrorsDays = Days(KeepErrorsDays),
            KeepPagesDays = Days(KeepPagesDays),
            KeepVisitsDays = Days(KeepVisitsDays),
        };
    }

    private static int Days(int? value) =>
        value is { } days ? Math.Clamp(days, ActivitySwitchSet.MinKeepDays, ActivitySwitchSet.MaxKeepDays) : ActivitySwitchSet.DefaultKeepDays;
}

/// <summary>Every switch of the activity log with its value decided.</summary>
public sealed record ActivitySwitchSet
{
    public const int DefaultKeepDays = 365;
    public const int MinKeepDays = 1;
    public const int MaxKeepDays = 3650;

    public bool SignIns { get; init; }
    public bool ChangingActions { get; init; }
    public bool Exports { get; init; }
    public bool RefusedAttempts { get; init; }
    public bool BackgroundJobs { get; init; }
    public bool BrowserErrors { get; init; }
    public bool PagesOpened { get; init; }
    public bool SensitiveReads { get; init; }
    public bool AnonymousVisits { get; init; }
    public bool SearchWords { get; init; }
    public bool NetworkAddress { get; init; }
    public bool BrowserDetails { get; init; }
    public bool AppVersion { get; init; }
    public bool SendToCollector { get; init; }
    public int KeepSignInsDays { get; init; } = DefaultKeepDays;
    public int KeepActionsDays { get; init; } = DefaultKeepDays;
    public int KeepExportsDays { get; init; } = DefaultKeepDays;
    public int KeepJobsDays { get; init; } = DefaultKeepDays;
    public int KeepErrorsDays { get; init; } = DefaultKeepDays;
    public int KeepPagesDays { get; init; } = DefaultKeepDays;
    public int KeepVisitsDays { get; init; } = DefaultKeepDays;

    /// <summary>Whether anything at all is collected; with nothing, the capture costs one field read.</summary>
    public bool Any =>
        SignIns || ChangingActions || Exports || RefusedAttempts || BackgroundJobs || BrowserErrors || PagesOpened
        || SensitiveReads || AnonymousVisits || SearchWords;

    /// <summary>
    /// What is kept about people beyond the Basic profile, by switch name: what the sign-in page has
    /// to tell people before they sign in. Empty when the switches go no further than Basic. Background
    /// jobs are not about a person and are left out; the application version is part of Basic.
    /// </summary>
    public IReadOnlyList<string> KeptBeyondBasic()
    {
        var kept = new List<string>();
        if (PagesOpened) kept.Add("pagesOpened");
        if (BrowserErrors) kept.Add("browserErrors");
        if (SensitiveReads) kept.Add("sensitiveReads");
        if (AnonymousVisits) kept.Add("anonymousVisits");
        if (SearchWords) kept.Add("searchWords");
        if (NetworkAddress) kept.Add("networkAddress");
        if (BrowserDetails) kept.Add("browserDetails");
        return kept;
    }

    /// <summary>The longest any record about a person is kept, in days.</summary>
    public int LongestKeptDays() =>
        new[] { KeepSignInsDays, KeepActionsDays, KeepExportsDays, KeepErrorsDays, KeepPagesDays, KeepVisitsDays }.Max();

    public static readonly ActivitySwitchSet Off = new();

    public static readonly ActivitySwitchSet Basic = new()
    {
        SignIns = true, ChangingActions = true, Exports = true, RefusedAttempts = true, AppVersion = true,
    };

    public static readonly ActivitySwitchSet Standard = Basic with
    {
        BackgroundJobs = true, BrowserErrors = true, PagesOpened = true, SensitiveReads = true, NetworkAddress = true,
    };

    public static readonly ActivitySwitchSet Full = Standard with
    {
        AnonymousVisits = true, SearchWords = true, BrowserDetails = true,
    };

    /// <summary>A profile's switches. Custom starts from nothing.</summary>
    public static ActivitySwitchSet Of(ActivityLogProfile profile) => profile switch
    {
        ActivityLogProfile.Basic => Basic,
        ActivityLogProfile.Standard => Standard,
        ActivityLogProfile.Full => Full,
        _ => Off,
    };

    /// <summary>The profile these switches are exactly, or Custom. Days kept and the collector do not count.</summary>
    public ActivityLogProfile Profile()
    {
        var switches = this with
        {
            SendToCollector = false,
            KeepSignInsDays = DefaultKeepDays, KeepActionsDays = DefaultKeepDays, KeepExportsDays = DefaultKeepDays,
            KeepJobsDays = DefaultKeepDays, KeepErrorsDays = DefaultKeepDays, KeepPagesDays = DefaultKeepDays,
            KeepVisitsDays = DefaultKeepDays,
        };
        foreach (var profile in new[] { ActivityLogProfile.Off, ActivityLogProfile.Basic, ActivityLogProfile.Standard, ActivityLogProfile.Full })
        {
            if (switches == Of(profile))
            {
                return profile;
            }
        }

        return ActivityLogProfile.Custom;
    }
}
