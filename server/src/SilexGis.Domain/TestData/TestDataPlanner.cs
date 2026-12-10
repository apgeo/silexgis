// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// Works out the whole world a run will write, from the profile alone. Pure and deterministic:
/// the same profile always gives the same plan, which is what makes a run repeatable and what the
/// tests compare.
/// </summary>
public static class TestDataPlanner
{
    /// <param name="profile">What to generate.</param>
    /// <param name="ground">
    /// The heights read from the installation's terrain, when it has any; without it every region
    /// gets the invented surface. The plan is a function of the profile and the ground together.
    /// </param>
    public static TestDataWorldPlan Plan(TestDataProfile profile, TestDataGround? ground = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ground ??= new TestDataGround(profile.Seed);
        var seed = profile.Seed;
        var regions = Regions(profile);
        var marking = profile.Marking;
        var pack = TestDataLanguagePacks.For(profile.Locale);

        var plannedRegions = regions
            .Select(region =>
            {
                var rng = TestDataRng.For(seed, "region:" + region.Code);
                return new PlannedRegion(
                    region,
                    pack.Mark(pack.AreaDescription(rng, region.MassifName, region.County), marking),
                    [.. region.SubAreas.Select(a => new PlannedSubArea(
                        a, pack.Mark(pack.AreaDescription(rng, a.Name, region.County), marking)))]);
            })
            .ToList();

        var caves = Caves(profile, regions, pack, ground);
        var people = TestDataPeoplePlanner.Plan(profile, regions, caves);
        if (people.Clubs.Count > 0)
        {
            caves = [.. caves.Select(c => c.Visibility == Visibility.CavingGroup
                ? c with { ClubIndex = TestDataPeoplePlanner.ClubFor(c, people.Clubs, TestDataRng.For(seed, "cave:club", c.Index)) }
                : c)];
        }

        var activity = TestDataActivityPlanner.Plan(profile, regions, caves, people);
        IReadOnlyList<PlannedCave> finalCaves = caves;
        if (profile.Realism.EdgeCases)
        {
            (finalCaves, people, activity) = TestDataEdgeCases.Apply(caves, people, activity, marking, pack);
        }

        // Last, so that nothing after it takes a trip away from the busy caver.
        activity = TestDataHotspots.WithBusyCaver(profile, people, activity);
        return new TestDataWorldPlan(profile, plannedRegions, finalCaves, people, activity);
    }

    /// <summary>The regions a profile places things in, in a fixed order.</summary>
    public static IReadOnlyList<TestDataRegion> Regions(TestDataProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Regions is { Count: > 0 } chosen
            ? [.. TestDataRegions.All.Where(r => chosen.Contains(r.Code))]
            : TestDataRegions.ForLocale(profile.Locale);
    }

    /// <summary>
    /// The invented ground height of a region at a point: a smooth surface between the region's
    /// lowest and highest ground. <see cref="TestDataGround"/> answers with the real height instead
    /// wherever the installation's terrain was read.
    /// </summary>
    public static double SurfaceHeight(TestDataRegion region, long seed, double lon, double lat)
    {
        ArgumentNullException.ThrowIfNull(region);
        var rng = TestDataRng.For(seed, "surface:" + region.Code);
        var (p1, p2, p3) = (rng.Between(0, 6.28), rng.Between(0, 6.28), rng.Between(0, 6.28));
        var xKm = (lon - region.West) * 111.32 * Math.Cos(lat * Math.PI / 180);
        var yKm = (lat - region.South) * 110.57;
        var shape = (0.55 * Math.Sin((xKm / 3.1) + p1) * Math.Cos((yKm / 2.7) + p2))
            + (0.45 * Math.Sin(((xKm + yKm) / 5.3) + p3));
        var unit = Math.Clamp((shape + 1) / 2, 0, 1);
        return region.SurfaceMinM + (unit * (region.SurfaceMaxM - region.SurfaceMinM));
    }

    private static List<PlannedCave> Caves(
        TestDataProfile profile, IReadOnlyList<TestDataRegion> regions, TestDataLanguagePack pack, TestDataGround ground)
    {
        var seed = profile.Seed;
        var count = profile.Caves.Count;
        if (regions.Count == 0 || count == 0)
        {
            return [];
        }

        var quotaRng = TestDataRng.For(seed, "caves:quotas");
        var v = profile.Access.VisibilityPercent;
        var visibility = TestDataQuota.Allocate(count,
        [
            (Visibility.Public, v.Public), (Visibility.Authenticated, v.Authenticated),
            (Visibility.CavingGroup, v.CavingGroup), (Visibility.Private, v.Private),
        ], quotaRng);
        var protectedFlags = TestDataQuota.Flags(count, profile.Access.LocationProtectedCavesPercent, quotaRng);
        var multiEntrance = TestDataQuota.Flags(count, profile.Caves.MultiEntrancePercent, quotaRng);
        var types = TestDataQuota.Allocate(count,
            [.. profile.Caves.TypeWeights.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => (w.Key, (double)w.Value))],
            quotaRng);
        var surveyed = TestDataQuota.Flags(count, profile.Caves.WithSurveyPercent, quotaRng);

        // A show cave or two in any run large enough to have a long cave worth showing.
        var showCaves = Math.Max(count >= 50 ? 1 : 0, count / 250);

        var takenNames = new HashSet<string>(StringComparer.Ordinal);
        var nextNumber = regions.ToDictionary(r => r.Code, _ => 0);
        var caves = new List<PlannedCave>(count);

        for (var i = 0; i < count; i++)
        {
            var rng = TestDataRng.For(seed, "cave", i);

            // Regions in turn, weighted towards the larger ones by how many sub-areas they have.
            var region = PickRegion(rng, regions);
            var type = types[i];
            var rock = rng.Weighted(region.RockWeights);

            var (lon, lat, subArea) = Place(rng, region);
            var altitude = ground.HeightAt(region, lon, lat);

            var name = pack.DistinctName(pack.CaveName(rng, type, region), takenNames, rng);
            nextNumber[region.Code] += rng.Between(1, 3);
            var code = $"{region.BasinCode}/{nextNumber[region.Code]}";

            var measures = Measures(rng, type, profile.Caves);
            var status = Status(rng, measures.Length);
            var isShowCave = showCaves > 0 && type == "cave" && measures.Length >= 300 && rng.Chance(0.25);
            if (isShowCave)
            {
                showCaves--;
            }

            var entranceCount = multiEntrance[i] ? rng.Between(2, type == "pit" ? 2 : 4) : 1;
            var entrances = Entrances(rng, region, ground, pack, lon, lat, altitude, entranceCount, type);
            var valley = rng.Pick(region.Valleys);
            var village = rng.Pick(region.Villages);

            var facts = new PlannedCaveFacts(type, region.MassifName, valley, altitude, measures.Length, measures.Depth, status == ExplorationStatus.Ongoing);
            caves.Add(Surveyed(region, seed, ground, pack, surveyed[i], profile.Marking, new PlannedCave
            {
                Index = i,
                RegionCode = region.Code,
                SubAreaIndex = subArea,
                Name = name,
                IdentificationCode = code,
                CaveTypeCode = type,
                RockTypeCode = rock,
                Visibility = visibility[i],
                LocationProtected = protectedFlags[i],
                Entrances = entrances,
                Description = pack.Mark(pack.CaveDescription(rng, facts), profile.Marking),
                OtherToponyms = rng.Chance(0.2) ? pack.OtherToponym(rng, region) : null,
                Website = isShowCave ? $"https://www.example.org/{pack.Phrases.ShowCaveWebPath}/{Slug(name)}" : null,
                Region = region.County,
                HydrographicBasin = region.Basin,
                Valley = valley,
                TributaryRiver = rng.Chance(0.7) ? rng.Pick(region.Rivers) : null,
                ClosestAddress = rng.Chance(0.8) ? pack.Format(pack.Phrases.ClosestAddress, village, region.County) : null,
                LandRegistryNumber = rng.Chance(0.1) ? pack.Format(pack.Phrases.LandRegistryNumber, rng.Between(10_000, 99_999)) : null,
                LocationNotes = rng.Chance(0.5) ? pack.LocationNotes(rng, village, valley) : null,
                RockAge = rng.Chance(0.6) ? rng.Pick(pack.RockAges) : null,
                SurveyedLength = measures.Length,
                EstimatedLength = status == ExplorationStatus.Ongoing && measures.Length is { } l
                    ? Round(l * (decimal)rng.Between(1.2, 3.0)) : null,
                RealExtension = measures.RealExtension,
                ProjectedExtension = measures.ProjectedExtension,
                Depth = measures.Depth,
                PositiveDepth = measures.PositiveDepth,
                NegativeDepth = measures.NegativeDepth,
                PotentialDepth = measures.Depth is { } d && (type == "pit" || status == ExplorationStatus.Ongoing) && rng.Chance(0.25)
                    ? Round(d * (decimal)rng.Between(1.2, 2.5)) : null,
                Altitude = Round((decimal)altitude),
                Volume = measures.Volume,
                Area = measures.Area,
                RamificationIndex = measures.RamificationIndex,
                CaveAge = rng.Chance(0.03) ? rng.Between(50, 2000) * 1000 : null,
                ExplorationStatus = status,
                ProtectionClass = rng.Chance(0.4) ? rng.Weighted(new Dictionary<string, int> { ["A"] = 5, ["B"] = 25, ["C"] = 40, ["D"] = 30 }) : null,
                IsShowCave = isShowCave,
                ShowCaveLength = isShowCave && measures.Length is { } shown ? Round(shown * 0.4m) : null,
                DiscoveryDate = rng.Chance(0.85) ? DiscoveryDate(rng, pack) : null,
                Discoverer = rng.Chance(0.75) ? Discoverer(rng, village, pack) : null,
            }));
        }

        return caves;
    }

    /// <summary>The last day a generated survey can carry, fixed so that a run is the same whenever it is made.</summary>
    public static DateOnly LastDay { get; } = new(2026, 10, 31);

    /// <summary>
    /// Grows the cave's survey from its main entrance, towards the length and depth drawn for it,
    /// and puts the survey's own measures in their place — so a cave's length, depth, extension,
    /// area and volume are its survey's, whether or not the survey itself is written.
    /// </summary>
    private static PlannedCave Surveyed(
        TestDataRegion region, long seed, TestDataGround ground, TestDataLanguagePack pack, bool withSurvey, TestDataMarkingProfile marking, PlannedCave cave)
    {
        var rng = TestDataRng.For(seed, "network", cave.Index);
        var main = cave.Entrances[0];
        var metresPerLon = 111_320 * Math.Cos(main.Lat * Math.PI / 180);
        const double metresPerLat = 110_570;
        var others = cave.Entrances.Skip(1)
            .Select(e => ((e.Lon - main.Lon) * metresPerLon, (e.Lat - main.Lat) * metresPerLat, e.AltitudeM - main.AltitudeM))
            .ToList();
        var first = FirstSurveyDay(cave.DiscoveryDate, rng);
        var network = CaveNetworkGenerator.Grow(
            new CaveNetworkRequest(
                CaveNetworkGenerator.ArchetypeFor(cave.CaveTypeCode, cave.RockTypeCode, rng),
                (double)(cave.SurveyedLength ?? 20),
                (double)(cave.Depth ?? 10),
                region.FractureAzimuthsDeg,
                others,
                (x, y) => ground.HeightAt(region, main.Lon + (x / metresPerLon), main.Lat + (y / metresPerLat)) - main.AltitudeM,
                first,
                LastDay),
            rng);

        var length = Round((decimal)network.LengthM);
        var extension = Round((decimal)network.ExtensionM);

        // The description tells the survey's numbers, so it is written again from them, from a
        // stream of its own so that nothing else about the cave moves.
        var facts = new PlannedCaveFacts(
            cave.CaveTypeCode, region.MassifName, cave.Valley, (double)(cave.Altitude ?? 0), length, Round((decimal)network.DepthM),
            cave.ExplorationStatus == ExplorationStatus.Ongoing);
        var description = pack.CaveDescription(TestDataRng.For(seed, "description", cave.Index), facts);
        return cave with
        {
            Description = pack.Mark(description, marking),
            Network = network,
            WithSurvey = withSurvey,
            SurveyedLength = length,
            Depth = Round((decimal)network.DepthM),
            PositiveDepth = Round((decimal)network.PositiveDepthM),
            NegativeDepth = Round((decimal)network.NegativeDepthM),
            RealExtension = cave.RealExtension is null ? null : extension,
            ProjectedExtension = cave.ProjectedExtension is null ? null : Round(extension * 0.92m),
            Area = cave.Area is null ? null : Round((decimal)network.PlanAreaM2),
            Volume = cave.Volume is null ? null : Round((decimal)network.VolumeM3),
            RamificationIndex = cave.RamificationIndex is null ? null : Math.Round((decimal)network.JunctionsPerHundredM, 2),
            EstimatedLength = cave.EstimatedLength is null ? null : Round(Math.Max(cave.EstimatedLength.Value, length * 1.2m)),
            PotentialDepth = cave.PotentialDepth is null ? null : Round(Math.Max(cave.PotentialDepth.Value, (decimal)network.DepthM * 1.2m)),
            ShowCaveLength = cave.ShowCaveLength is null ? null : Round(length * 0.4m),
        };
    }

    /// <summary>The first survey of a cave: in its year of discovery when the register has one, else some time after 1960.</summary>
    private static DateOnly FirstSurveyDay(string? discovery, TestDataRng rng)
    {
        var year = discovery is { Length: >= 4 } d && int.TryParse(d[..4], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var y)
            ? y
            : rng.Between(1960, 2020);
        year = Math.Clamp(year, 1955, LastDay.Year);
        return new DateOnly(year, rng.Between(5, 9), rng.Between(1, 28));
    }

    private static TestDataRegion PickRegion(TestDataRng rng, IReadOnlyList<TestDataRegion> regions)
    {
        var weights = regions.ToDictionary(r => r.Code, r => 2 + r.SubAreas.Count);
        var code = rng.Weighted(weights);
        return regions.First(r => r.Code == code);
    }

    /// <summary>Most caves cluster in the sub-areas (plateaus, valley sides); the rest anywhere in the massif.</summary>
    private static (double Lon, double Lat, int? SubArea) Place(TestDataRng rng, TestDataRegion region)
    {
        if (region.SubAreas.Count > 0 && rng.Chance(0.7))
        {
            var index = rng.Next(region.SubAreas.Count);
            var a = region.SubAreas[index];
            return (rng.Between(a.West, a.East), rng.Between(a.South, a.North), index);
        }

        for (var attempt = 0; attempt < 50; attempt++)
        {
            var lon = rng.Between(region.West, region.East);
            var lat = rng.Between(region.South, region.North);
            if (region.Contains(lon, lat))
            {
                return (lon, lat, null);
            }
        }

        return ((region.West + region.East) / 2, (region.South + region.North) / 2, null);
    }

    private sealed record CaveMeasures(
        decimal? Length,
        decimal? Depth,
        decimal? PositiveDepth,
        decimal? NegativeDepth,
        decimal? RealExtension,
        decimal? ProjectedExtension,
        decimal? Area,
        decimal? Volume,
        decimal? RamificationIndex);

    /// <summary>
    /// Length and depth by kind of cave. Provisional: once caves get surveys of their own, these
    /// are computed from the survey instead of drawn.
    /// </summary>
    private static CaveMeasures Measures(TestDataRng rng, string type, TestDataCaveProfile caves)
    {
        double length;
        double depth;
        double positiveShare;
        switch (type)
        {
            case "pit":
                depth = rng.LogNormal(25, 1.0, 6, 650);
                length = depth * rng.Between(1.1, 2.5);
                positiveShare = 0;
                break;
            case "rock_shelter":
                length = rng.Between(3.0, 25.0);
                depth = rng.Between(0.0, 3.0);
                positiveShare = 0.5;
                break;
            case "mine":
                length = rng.Between(20.0, 1500.0);
                depth = rng.Between(0.0, 60.0);
                positiveShare = 0.3;
                break;
            case "spring_cave":
                length = rng.LogNormal(caves.LengthMedianM * 0.8, caves.LengthSigma, 5, caves.MaxLengthM);
                depth = Math.Min(length * rng.Between(0.02, 0.15), 250);
                positiveShare = 0.8;
                break;
            default:
                length = rng.LogNormal(caves.LengthMedianM, caves.LengthSigma, 5, caves.MaxLengthM);
                depth = Math.Min(length * rng.Between(0.03, 0.25), 900);
                positiveShare = rng.Between(0.0, 0.4);
                break;
        }

        var positive = depth * positiveShare;
        var real = length > 100 ? length * rng.Between(0.3, 0.7) : (double?)null;
        var hasVolume = length > 200 && rng.Chance(0.5);
        var area = hasVolume ? length * rng.Between(2.0, 8.0) : (double?)null;

        return new CaveMeasures(
            Round((decimal)length),
            Round((decimal)depth),
            Round((decimal)positive),
            Round((decimal)(depth - positive)),
            real is { } r ? Round((decimal)r) : null,
            real is { } p ? Round((decimal)(p * rng.Between(0.85, 1.0))) : null,
            area is { } a ? Round((decimal)a) : null,
            area is { } av ? Round((decimal)(av * rng.Between(2.0, 10.0))) : null,
            length > 300 ? Math.Round((decimal)rng.Between(1.0, 3.0), 2) : null);
    }

    private static ExplorationStatus Status(TestDataRng rng, decimal? length) =>
        rng.Weighted(new Dictionary<string, int>
        {
            ["finished"] = 45,
            ["ongoing"] = length > 500 ? 45 : 20,
            ["unknown"] = 20,
            ["abandoned"] = 10,
        }) switch
        {
            "finished" => ExplorationStatus.Finished,
            "ongoing" => ExplorationStatus.Ongoing,
            "abandoned" => ExplorationStatus.Abandoned,
            _ => ExplorationStatus.Unknown,
        };

    private static List<PlannedEntrance> Entrances(
        TestDataRng rng, TestDataRegion region, TestDataGround ground, TestDataLanguagePack pack, double lon, double lat, double altitude, int count, string type)
    {
        var entrances = new List<PlannedEntrance>(count);
        for (var e = 0; e < count; e++)
        {
            var (eLon, eLat, eAlt) = (lon, lat, altitude);
            if (e > 0)
            {
                // Within a few hundred metres of the main one, as a second way into the same cave is.
                var distanceM = rng.Between(30.0, 400.0);
                var bearing = rng.Between(0, 2 * Math.PI);
                eLat = lat + (distanceM * Math.Cos(bearing) / 110_570);
                eLon = lon + (distanceM * Math.Sin(bearing) / (111_320 * Math.Cos(lat * Math.PI / 180)));
                eAlt = ground.HeightAt(region, eLon, eLat);
            }

            var quality = rng.Weighted(new Dictionary<string, int> { ["gps"] = 60, ["map"] = 20, ["estimated"] = 10, ["unknown"] = 10 }) switch
            {
                "gps" => PositionQuality.Gps,
                "map" => PositionQuality.Map,
                "estimated" => PositionQuality.Estimated,
                _ => PositionQuality.Unknown,
            };

            entrances.Add(new PlannedEntrance(
                pack.EntranceName(e),
                eLon,
                eLat,
                Math.Round(eAlt, 1),
                type == "mine" ? TestDataVocabulary.ArtificialEntrance : rng.Weighted(TestDataVocabulary.NaturalEntranceWeights),
                e == 0,
                quality,
                quality == PositionQuality.Gps ? new DateOnly(rng.Between(2005, 2025), rng.Between(1, 12), rng.Between(1, 28)) : null));
        }

        return entrances;
    }

    private static string DiscoveryDate(TestDataRng rng, TestDataLanguagePack pack)
    {
        var year = (int)Math.Round(1952 + (73 * Math.Pow(rng.NextDouble(), 0.8)));
        return rng.Next(10) switch
        {
            < 6 => year.ToString(System.Globalization.CultureInfo.InvariantCulture),
            < 9 => new DateOnly(year, rng.Between(1, 12), rng.Between(1, 28)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            _ => rng.Pick(pack.Phrases.DiscoveryEras),
        };
    }

    private static string Discoverer(TestDataRng rng, string village, TestDataLanguagePack pack) =>
        rng.Next(10) switch
        {
            < 7 => pack.HistoricPersonName(rng),
            < 9 => $"{pack.HistoricPersonName(rng)}, {pack.HistoricPersonName(rng)}",
            _ => pack.Format(pack.Phrases.DiscoveredByLocals, village),
        };

    private static decimal Round(decimal value) => Math.Round(value, 1);

    private static string Slug(string name) => Entities.Tag.Slugify(name);
}
