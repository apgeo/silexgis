// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>What makes a profile runnable. Pure; the API and the command line ask the same question.</summary>
public static class TestDataProfileRules
{
    /// <summary>A profile asking for more caves than this is refused whatever the deployment allows.</summary>
    public const int AbsoluteMaxCaves = 50_000;

    public const int MaxClubs = 500;

    public const int MaxOrganisations = 50;

    public const int MaxCavers = 100_000;

    public const int MaxAccounts = 10_000;

    public const int MaxTrips = 200_000;

    /// <summary>The most one busy spot may be loaded with: far past anything a page lists at once, short of a run that never ends.</summary>
    public const int MaxHotspot = 5_000;

    public const int MaxResourceLinks = 200_000;

    /// <summary>The problems with <paramref name="profile"/>, each as a short sentence; empty when it can run.</summary>
    public static IReadOnlyList<string> Problems(TestDataProfile profile, int maxCaves)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var problems = new List<string>();

        if (!TestDataLocales.All.Contains(profile.Locale))
        {
            problems.Add($"locale must be one of: {string.Join(", ", TestDataLocales.All)}.");
        }
        else if (!TestDataRegions.HasPack(profile.Locale))
        {
            problems.Add($"the '{profile.Locale}' language pack is not available yet.");
        }

        if (profile.Regions is { Count: > 0 } regions)
        {
            var unknown = regions.Where(r => TestDataRegions.Find(r) is null).ToList();
            if (unknown.Count > 0)
            {
                problems.Add($"unknown region(s): {string.Join(", ", unknown)}.");
            }
        }

        var caves = profile.Caves;
        var limit = Math.Min(maxCaves, AbsoluteMaxCaves);
        if (caves.Count < 1 || caves.Count > limit)
        {
            problems.Add($"caves.count must be between 1 and {limit}.");
        }

        if (caves.TypeWeights.Count == 0 || caves.TypeWeights.Values.Any(w => w < 0) || caves.TypeWeights.Values.Sum() <= 0)
        {
            problems.Add("caves.typeWeights must name at least one type with a positive weight, and none negative.");
        }

        var unknownTypes = caves.TypeWeights.Keys.Where(k => !TestDataVocabulary.CaveTypes.Contains(k)).ToList();
        if (unknownTypes.Count > 0)
        {
            problems.Add($"unknown cave type(s) in caves.typeWeights: {string.Join(", ", unknownTypes)}.");
        }

        if (caves.LengthMedianM is <= 0 or > 100_000 || caves.LengthSigma is <= 0 or > 5
            || caves.MaxLengthM < caves.LengthMedianM || caves.MaxLengthM > 1_000_000)
        {
            problems.Add("caves length: the median must be positive, sigma between 0 and 5, and the maximum at least the median (at most 1,000 km).");
        }

        Percent(problems, "caves.multiEntrancePercent", caves.MultiEntrancePercent);
        Percent(problems, "caves.withSurveyPercent", caves.WithSurveyPercent);

        var people = profile.People;
        if (people.Clubs is < 0 or > MaxClubs || people.Organisations is < 0 or > MaxOrganisations)
        {
            problems.Add($"people.clubs must be between 0 and {MaxClubs}, and people.organisations between 0 and {MaxOrganisations}.");
        }

        if (people.Cavers is < 0 or > MaxCavers)
        {
            problems.Add($"people.cavers must be between 0 and {MaxCavers}.");
        }

        if (people.Accounts < 0 || people.Accounts > people.Cavers || people.Accounts > MaxAccounts)
        {
            problems.Add($"people.accounts must be between 0 and the number of cavers (at most {MaxAccounts}): every account is a caver on the roster.");
        }

        Percent(problems, "people.foreignGuestPercent", people.ForeignGuestPercent);
        Percent(problems, "people.twoClubsPercent", people.TwoClubsPercent);

        var timeline = profile.Timeline;
        if (timeline.Trips is < 0 or > MaxTrips)
        {
            problems.Add($"timeline.trips must be between 0 and {MaxTrips}.");
        }

        if (timeline.TripsFromYear < 1950 || timeline.TripsFromYear > TestDataPlanner.LastDay.Year)
        {
            problems.Add($"timeline.tripsFromYear must be between 1950 and {TestDataPlanner.LastDay.Year}.");
        }

        if (timeline.ExpeditionYears is < 0 or > 60)
        {
            problems.Add("timeline.expeditionYears must be between 0 and 60.");
        }

        var documents = profile.Documents;
        if (documents.PhotosPerCaveMax is < 0 or > 50 || documents.DocumentsPerCaveMax is < 0 or > 20)
        {
            problems.Add("documents.photosPerCaveMax must be between 0 and 50, and documents.documentsPerCaveMax between 0 and 20.");
        }

        if (documents.PhotoWidth is < 200 or > 6000)
        {
            problems.Add("documents.photoWidth must be between 200 and 6000 pixels.");
        }

        Percent(problems, "documents.tripReportPercent", documents.TripReportPercent);

        var geodata = profile.Geodata;
        foreach (var (name, value, max) in new[]
                 {
                     ("geofiles", geodata.Geofiles, 500), ("georeferencedMaps", geodata.GeoreferencedMaps, 100),
                     ("cavePlans", geodata.CavePlans, 2000), ("stagedImports", geodata.StagedImports, 20),
                     ("surveyUploads", geodata.SurveyUploads, 200), ("pointClouds", geodata.PointClouds, 20),
                     ("recordings", geodata.Recordings, 2000), ("syncSets", geodata.SyncSets, 50),
                 })
        {
            if (value < 0 || value > max)
            {
                problems.Add($"geodata.{name} must be between 0 and {max}.");
            }
        }

        var access = profile.Access;
        var v = access.VisibilityPercent;
        foreach (var (name, value) in new[]
                 {
                     ("public", v.Public), ("authenticated", v.Authenticated),
                     ("cavingGroup", v.CavingGroup), ("private", v.Private),
                 })
        {
            Percent(problems, $"access.visibilityPercent.{name}", value);
        }

        if (Math.Abs(v.Public + v.Authenticated + v.CavingGroup + v.Private - 100) > 0.001)
        {
            problems.Add("access.visibilityPercent must add up to 100.");
        }

        Percent(problems, "access.locationProtectedCavesPercent", access.LocationProtectedCavesPercent);
        Percent(problems, "access.exactLocationGrantAccountsPercent", access.ExactLocationGrantAccountsPercent);
        Percent(problems, "access.denyOrObjectGrantPercent", access.DenyOrObjectGrantPercent);

        var hotspots = profile.Hotspots;
        foreach (var (name, value, max) in new[]
                 {
                     ("busyCaverTrips", hotspots.BusyCaverTrips, MaxHotspot), ("busyTagItems", hotspots.BusyTagItems, MaxHotspot),
                     ("busyCaveLinks", hotspots.BusyCaveLinks, MaxHotspot), ("resourceLinks", hotspots.ResourceLinks, MaxResourceLinks),
                 })
        {
            if (value < 0 || value > max)
            {
                problems.Add($"hotspots.{name} must be between 0 and {max}.");
            }
        }

        var tag = profile.Marking.Tag;
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 64 || Entities.Tag.Slugify(tag).Length == 0)
        {
            problems.Add("marking.tag must be a tag name of 1 to 64 characters with at least one letter or digit.");
        }

        return problems;
    }

    private static void Percent(List<string> problems, string name, double value)
    {
        if (value is < 0 or > 100 || double.IsNaN(value))
        {
            problems.Add($"{name} must be between 0 and 100.");
        }
    }
}
