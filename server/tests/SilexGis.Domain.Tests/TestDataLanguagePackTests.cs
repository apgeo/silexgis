// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;
using Shouldly;
using SilexGis.Domain.TestData;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The language packs: both are complete and fill the same slots, the English pack writes English
/// and plans as deterministically as the Romanian one, and any pack can be placed in any region.
/// </summary>
public partial class TestDataLanguagePackTests
{
    private static readonly TestDataProfile English = TestDataProfiles.Small with
    {
        Locale = TestDataLocales.English,
        Realism = new TestDataRealismProfile { EdgeCases = false },
    };

    /// <summary>Letters only Romanian writes; the English pack's own text never has them (Welsh has â and î, so those are allowed).</summary>
    private static bool HasRomanianLetters(string text) => text.IndexOfAny(['ș', 'ț', 'ă', 'Ș', 'Ț', 'Ă', 'ş', 'ţ']) >= 0;

    [GeneratedRegex(@"\{(\d+)(?::[^}]*)?\}")]
    private static partial Regex Placeholder();

    public static TheoryData<string> Locales => [.. TestDataLocales.All];

    [Fact]
    public void Every_locale_the_profile_accepts_has_a_pack_and_every_pack_its_own_regions()
    {
        foreach (var locale in TestDataLocales.All)
        {
            var pack = TestDataLanguagePacks.For(locale);
            pack.Locale.ShouldBe(locale);
            pack.Regions.ShouldNotBeEmpty();
            pack.Regions.ShouldAllBe(r => r.Locale == locale);
            pack.Towns.ShouldAllBe(t => pack.Regions.Any(r => r.Code == t.HomeRegionCode), $"a {locale} town's home region is not in its pack");
            pack.RockAges.ShouldNotBeEmpty();
        }

        TestDataRegions.All.Select(r => r.Code).Distinct().Count().ShouldBe(TestDataRegions.All.Count, "region codes are unique across packs");
        Should.Throw<ArgumentOutOfRangeException>(() => TestDataLanguagePacks.For("fr"));
    }

    [Fact]
    public void Both_packs_fill_the_same_slots_with_lists_of_the_same_length_and_templates_with_the_same_placeholders()
    {
        var ro = TestDataPhrasesRo.Instance;
        var en = TestDataPhrasesEn.Instance;
        foreach (var property in typeof(TestDataPhrases).GetProperties())
        {
            var a = property.GetValue(ro);
            var b = property.GetValue(en);
            switch (a)
            {
                case IReadOnlyDictionary<string, string> map:
                    ((IReadOnlyDictionary<string, string>)b!).Keys.Order().ShouldBe(map.Keys.Order(), property.Name);
                    break;
                case IReadOnlyList<string> list:
                    ((IReadOnlyList<string>)b!).Count.ShouldBe(list.Count, property.Name);
                    ((IReadOnlyList<string>)b!).ShouldAllBe(s => !string.IsNullOrWhiteSpace(s), property.Name);
                    break;
                case string text:
                    Placeholders((string)b!).ShouldBe(Placeholders(text), property.Name);
                    ((string)b!).ShouldNotBeNullOrWhiteSpace(property.Name);
                    break;
            }
        }

        foreach (var trip in TestDataVocabularyTripTypes())
        {
            ro.TripTitlePrefixes.ShouldContainKey(trip);
        }
    }

    [Fact]
    public void Every_template_fills_in_both_cultures()
    {
        foreach (var pack in TestDataLanguagePacks.All)
        {
            foreach (var property in typeof(TestDataPhrases).GetProperties().Where(p => p.PropertyType == typeof(string)))
            {
                var template = (string)property.GetValue(pack.Phrases)!;
                var count = Placeholders(template).DefaultIfEmpty(-1).Max() + 1;
                if (count == 0 || property.Name == nameof(TestDataPhrases.ReportTemplateBody))
                {
                    continue;
                }

                var values = Enumerable.Range(0, count).Select(i => (object)(property.Name == nameof(TestDataPhrases.GeofileDescription) ? new DateOnly(2024, 6, 1) : $"v{i}")).ToArray();
                Should.NotThrow(() => pack.Format(template, values), $"{pack.Locale}.{property.Name}");
            }

            pack.Format(pack.Phrases.GeofileDescription, new DateOnly(2024, 6, 1)).ShouldContain("2024");
        }
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public void Names_and_texts_are_deterministic_and_never_empty(string locale)
    {
        var pack = TestDataLanguagePacks.For(locale);
        foreach (var region in pack.Regions)
        {
            foreach (var type in TestDataVocabulary.CaveTypes)
            {
                for (var i = 0; i < 40; i++)
                {
                    var name = pack.CaveName(TestDataRng.For(5, "name:" + region.Code + type, i), type, region);
                    name.ShouldNotBeNullOrWhiteSpace();
                    pack.CaveName(TestDataRng.For(5, "name:" + region.Code + type, i), type, region).ShouldBe(name);
                }
            }

            pack.OtherToponym(TestDataRng.For(5, "other"), region).ShouldNotBeNullOrWhiteSpace();
            pack.AreaDescription(TestDataRng.For(5, "area"), region.MassifName, region.County).ShouldNotBeNullOrWhiteSpace();
            pack.LocationNotes(TestDataRng.For(5, "notes"), region.Villages[0], region.Valleys[0]).ShouldNotBeNullOrWhiteSpace();
        }

        var taken = new HashSet<string>(StringComparer.Ordinal);
        var rng = TestDataRng.For(5, "distinct");
        Enumerable.Range(0, 30).Select(_ => pack.DistinctName("Same", taken, rng)).Distinct().Count().ShouldBe(30);
        pack.EntranceName(0).ShouldNotBe(pack.EntranceName(1));
        pack.EntranceName(40).ShouldContain("41");
        foreach (var kind in Enum.GetValues<TestDataDocumentKind>())
        {
            var body = pack.DocumentBody(TestDataRng.For(5, "doc", (int)kind), kind, "Cave X", "Massif Y", 2012, ["A B", "C D"]);
            body.Split(' ', '\n').Length.ShouldBeGreaterThan(60, $"{locale} {kind}");
            pack.DocumentBody(TestDataRng.For(5, "doc", (int)kind), kind, "Cave X", "Massif Y", 2012, ["A B", "C D"]).ShouldBe(body);
            pack.DocumentBody(TestDataRng.For(5, "doc", (int)kind), kind, "Cave X", "Massif Y", 2012, []).ShouldNotBeNullOrWhiteSpace();
            pack.DocumentTitle(TestDataRng.For(5, "title", (int)kind), kind, "Cave X", 2012).ShouldNotBeNullOrWhiteSpace();
        }

        pack.Footer("tg").ShouldContain("tg");
    }

    [Fact]
    public void The_english_pack_writes_english_and_its_numbers_do_not_depend_on_the_machine()
    {
        var pack = TestDataPackEn.Instance;
        var texts = new List<string>();
        foreach (var region in pack.Regions)
        {
            for (var i = 0; i < 30; i++)
            {
                var rng = TestDataRng.For(9, "en", i);
                texts.Add(pack.CaveName(rng, "cave", region));
                texts.Add(pack.CaveDescription(rng, new PlannedCaveFacts("pit", region.MassifName, region.Valleys[0], 412.5, 120.5m, 48.2m, true)));
                texts.Add(pack.ChamberName(rng));
                texts.Add(pack.PhotoCaption(rng, "Cave X", i % 2 == 0 ? "Mud Hall" : null));
                texts.Add(pack.Comment(rng));
                texts.Add(pack.ClubName(rng, pack.ShuffledClubQualifiers(rng)[0], pack.Towns[i % pack.Towns.Count].Name));
                texts.Add(pack.Person(rng, 0.5).Full);
            }
        }

        foreach (var kind in Enum.GetValues<TestDataDocumentKind>())
        {
            texts.Add(pack.DocumentBody(TestDataRng.For(9, "body", (int)kind), kind, "Cave X", "Massif Y", 1999, ["A B"]));
        }

        texts.ShouldAllBe(t => !HasRomanianLetters(t));

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ro-RO");
            var underRomanian = pack.CaveDescription(TestDataRng.For(1, "c"), new PlannedCaveFacts("cave", "M", "V", 412.5, 120.5m, 48.2m, false));
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            pack.CaveDescription(TestDataRng.For(1, "c"), new PlannedCaveFacts("cave", "M", "V", 412.5, 120.5m, 48.2m, false)).ShouldBe(underRomanian);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void An_english_profile_plans_the_same_world_twice_in_its_own_regions_and_words()
    {
        var plan = TestDataPlanner.Plan(English);
        var again = TestDataPlanner.Plan(English);

        again.Caves.Select(c => (c.Name, c.IdentificationCode, c.Description)).ShouldBe(plan.Caves.Select(c => (c.Name, c.IdentificationCode, c.Description)));
        plan.Regions.Select(r => r.Region.Code).ShouldBe(TestDataPackEn.Instance.Regions.Select(r => r.Code));
        plan.Caves.Select(c => c.Name).Distinct().Count().ShouldBe(plan.Caves.Count);
        plan.Caves.ShouldAllBe(c => !HasRomanianLetters(c.Name) && !HasRomanianLetters(c.Description!));
        plan.Caves.ShouldAllBe(c => c.Description!.EndsWith(TestDataPackEn.Instance.Footer("testgenerated"), StringComparison.Ordinal));
        plan.People.Clubs.ShouldAllBe(c => !HasRomanianLetters(c.Name));
        plan.Activity.Trips.ShouldAllBe(t => !HasRomanianLetters(t.Title));
        plan.Activity.Expeditions.ShouldAllBe(e => !HasRomanianLetters(e.Name));
        plan.People.Cavers.Where(c => !c.ForeignGuest).ShouldAllBe(c => !HasRomanianLetters(c.FullName));
    }

    [Fact]
    public void A_pack_can_be_placed_in_another_packs_regions()
    {
        var plan = TestDataPlanner.Plan(English with { Regions = ["bucegi", "mendip"] });

        plan.Caves.Select(c => c.RegionCode).Distinct().Order().ShouldBe(["bucegi", "mendip"]);
        plan.Caves.ShouldAllBe(c => !HasRomanianLetters(c.Description!.Split('\n')[0]) || c.RegionCode == "bucegi");
        TestDataPlanner.Plan(TestDataProfiles.Small).Caves.Select(c => c.Name).ShouldNotBe(plan.Caves.Select(c => c.Name));
    }

    private static List<int> Placeholders(string template) =>
        [.. Placeholder().Matches(template).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order()];

    private static IEnumerable<string> TestDataVocabularyTripTypes() =>
        ["exploration", "survey", "maintenance", "training", "tourism", "science", "rescue", "other", TestDataActivityPlanner.AddedTripTypeCode];
}
