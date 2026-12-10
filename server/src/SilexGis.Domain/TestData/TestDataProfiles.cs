// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>The profiles the generator ships with, by name.</summary>
public static class TestDataProfiles
{
    public const string SmallName = "small";

    public const string DefaultName = "default";

    public const string LargeName = "large";

    /// <summary>A few dozen caves: for development, a quick look, and the tests.</summary>
    public static TestDataProfile Small { get; } = new()
    {
        Caves = new TestDataCaveProfile { Count = 25 },
        People = new TestDataPeopleProfile { Clubs = 3, Organisations = 1, Cavers = 30, Accounts = 12 },
        Timeline = new TestDataTimelineProfile { Trips = 60, ExpeditionYears = 2 },
        Geodata = new TestDataGeodataProfile { Geofiles = 8, GeoreferencedMaps = 4, CavePlans = 4, StagedImports = 1, SurveyUploads = 2, PointClouds = 1, Recordings = 4, SyncSets = 2 },
        Hotspots = new TestDataHotspotsProfile { BusyCaverTrips = 30, BusyTagItems = 20, BusyCaveLinks = 30, ResourceLinks = 150 },
    };

    /// <summary>The 500 caves the generator is sized for.</summary>
    public static TestDataProfile Default { get; } = new();

    /// <summary>Ten times the default, for measuring how the application copes with volume.</summary>
    public static TestDataProfile Large { get; } = new()
    {
        Caves = new TestDataCaveProfile { Count = 5000 },
        People = new TestDataPeopleProfile { Clubs = 40, Organisations = 4, Cavers = 2500, Accounts = 400 },
        Timeline = new TestDataTimelineProfile { Trips = 20000, ExpeditionYears = 20 },
        Geodata = new TestDataGeodataProfile { Geofiles = 120, GeoreferencedMaps = 20, CavePlans = 200, StagedImports = 6, SurveyUploads = 40, PointClouds = 6, Recordings = 120, SyncSets = 12 },
        Hotspots = new TestDataHotspotsProfile { BusyCaverTrips = 400, BusyTagItems = 250, BusyCaveLinks = 400, ResourceLinks = 6000 },
    };

    public static IReadOnlyDictionary<string, TestDataProfile> All { get; } = new Dictionary<string, TestDataProfile>
    {
        [SmallName] = Small,
        [DefaultName] = Default,
        [LargeName] = Large,
    };
}
