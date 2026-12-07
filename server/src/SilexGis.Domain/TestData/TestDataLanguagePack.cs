// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.TestData;

/// <summary>
/// Everything a run writes in words: the names of caves, places, people and clubs, the texts, and
/// the short labels the writers give the rows they add. A profile's <c>locale</c> picks one pack;
/// the rest of the generator never holds a sentence of its own.
/// </summary>
/// <remarks>
/// <para>
/// A pack is a whole language rather than a translation table, because names are made by grammar
/// and not by word swaps: a Romanian cave name agrees with the gender of its generic word, a British
/// one is a compound with the generic word last. So each pack carries its own generators, and only
/// the plain labels (<see cref="Phrases"/>) are a record both packs fill in.
/// </para>
/// <para>
/// Regions are a separate choice. A pack has a default region set, but a profile may name regions
/// of any pack, so English names can be placed in Romanian massifs and the other way round.
/// </para>
/// </remarks>
public abstract class TestDataLanguagePack
{
    /// <summary>The profile locale that picks this pack.</summary>
    public abstract string Locale { get; }

    /// <summary>The culture dates and numbers in this pack's sentences are written in.</summary>
    public abstract CultureInfo Culture { get; }

    /// <summary>The regions a run in this language uses when the profile names none.</summary>
    public abstract IReadOnlyList<TestDataRegion> Regions { get; }

    /// <summary>Geological ages a karst rock in this pack's regions is plausibly given.</summary>
    public abstract IReadOnlyList<string> RockAges { get; }

    /// <summary>The plain labels and sentence templates the planners and writers use.</summary>
    public abstract TestDataPhrases Phrases { get; }

    // Names

    public abstract string CaveName(TestDataRng rng, string caveType, TestDataRegion region);

    public abstract string OtherToponym(TestDataRng rng, TestDataRegion region);

    /// <summary>Makes a name unique among those already given, and records it as given.</summary>
    public abstract string DistinctName(string name, ISet<string> taken, TestDataRng rng);

    public abstract string EntranceName(int index);

    /// <summary>A historic discoverer's full name.</summary>
    public abstract string HistoricPersonName(TestDataRng rng);

    /// <summary>The name of a place inside a cave: a chamber, a gallery, a pitch.</summary>
    public abstract string ChamberName(TestDataRng rng);

    // People and clubs

    public abstract IReadOnlyList<TestDataTown> Towns { get; }

    public abstract IReadOnlyList<TestDataGuestCountry> GuestCountries { get; }

    public abstract IReadOnlyList<string> ShuffledClubQualifiers(TestDataRng rng);

    public abstract string ClubName(TestDataRng rng, string qualifier, string town);

    public abstract string OrganisationName(TestDataRng rng, string qualifier);

    public abstract string ClubDescription(TestDataRng rng, string name, string town, string massif, int founded);

    public abstract string OrganisationDescription(string name);

    /// <summary>A person's name, in the region's second naming tradition at <paramref name="minorityShare"/>.</summary>
    public abstract TestDataPersonName Person(TestDataRng rng, double minorityShare);

    public abstract TestDataPersonName Guest(TestDataRng rng, TestDataGuestCountry country);

    public abstract string Nickname(TestDataRng rng);

    public abstract string CaverNote(TestDataRng rng);

    public abstract string Bio(TestDataRng rng);

    public abstract string Street(TestDataRng rng);

    // Texts

    public abstract string CaveDescription(TestDataRng rng, PlannedCaveFacts cave);

    public abstract string AreaDescription(TestDataRng rng, string name, string county);

    public abstract string LocationNotes(TestDataRng rng, string village, string valley);

    /// <summary>The line every generated description ends with, so nobody takes it for a real register entry.</summary>
    public abstract string Footer(string tag);

    public abstract string DocumentTitle(TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, int year);

    public abstract string DocumentBody(
        TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, string massif, int year, IReadOnlyList<string> people);

    public abstract string PhotoCaption(TestDataRng rng, string cave, string? chamber);

    public abstract string Comment(TestDataRng rng);

    public abstract string AlbumTitle(TestDataRng rng, string cave, int year);

    public abstract string CabinetName(TestDataRng rng, string clubOrArea);

    /// <summary>
    /// A note by a visiting caver from abroad. Guests write in their working language, English, so
    /// an archive in either language holds a few reports by outsiders.
    /// </summary>
    public string GuestReport(TestDataRng rng, string cave, int year) => TestDataCorpusRo.EnglishGuestReport(rng, cave, year);

    /// <summary>A description with the generated-data footer, when the profile asks for one.</summary>
    public string Mark(string text, TestDataMarkingProfile marking)
    {
        ArgumentNullException.ThrowIfNull(marking);
        return marking.DescriptionFooter ? $"{text}\n\n{Footer(marking.Tag)}" : text;
    }

    /// <summary>A sentence template from <see cref="Phrases"/> filled in this pack's culture.</summary>
    public string Format(string template, params object?[] values) => string.Format(Culture, template, values);
}

/// <summary>The Romanian pack: the default, and the one every test and test-instance run uses.</summary>
public sealed class TestDataPackRo : TestDataLanguagePack
{
    public static TestDataPackRo Instance { get; } = new();

    private TestDataPackRo()
    {
    }

    public override string Locale => TestDataLocales.Romanian;

    public override CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("ro-RO");

    public override IReadOnlyList<TestDataRegion> Regions => TestDataRegions.Romanian;

    public override IReadOnlyList<string> RockAges => TestDataVocabulary.RockAgesRo;

    public override TestDataPhrases Phrases => TestDataPhrasesRo.Instance;

    public override string CaveName(TestDataRng rng, string caveType, TestDataRegion region) => TestDataNamesRo.CaveName(rng, caveType, region);

    public override string OtherToponym(TestDataRng rng, TestDataRegion region) => TestDataNamesRo.OtherToponym(rng, region);

    public override string DistinctName(string name, ISet<string> taken, TestDataRng rng) => TestDataNamesRo.Distinct(name, taken, rng);

    public override string EntranceName(int index) => TestDataNamesRo.EntranceName(index);

    public override string HistoricPersonName(TestDataRng rng) => TestDataNamesRo.PersonName(rng);

    public override string ChamberName(TestDataRng rng) => TestDataCorpusRo.ChamberName(rng);

    public override IReadOnlyList<TestDataTown> Towns => TestDataPeopleRo.Towns;

    public override IReadOnlyList<TestDataGuestCountry> GuestCountries => TestDataPeopleRo.GuestCountries;

    public override IReadOnlyList<string> ShuffledClubQualifiers(TestDataRng rng) => TestDataPeopleRo.ShuffledQualifiers(rng);

    public override string ClubName(TestDataRng rng, string qualifier, string town) => TestDataPeopleRo.ClubName(rng, qualifier, town);

    public override string OrganisationName(TestDataRng rng, string qualifier) => TestDataPeopleRo.OrganisationName(rng, qualifier);

    public override string ClubDescription(TestDataRng rng, string name, string town, string massif, int founded) =>
        TestDataPeopleRo.ClubDescription(rng, name, town, massif, founded);

    public override string OrganisationDescription(string name) => TestDataPeopleRo.OrganisationDescription(name);

    public override TestDataPersonName Person(TestDataRng rng, double minorityShare) => TestDataPeopleRo.Person(rng, minorityShare);

    public override TestDataPersonName Guest(TestDataRng rng, TestDataGuestCountry country) => TestDataPeopleRo.Guest(rng, country);

    public override string Nickname(TestDataRng rng) => TestDataPeopleRo.Nickname(rng);

    public override string CaverNote(TestDataRng rng) => TestDataPeopleRo.CaverNote(rng);

    public override string Bio(TestDataRng rng) => TestDataPeopleRo.Bio(rng);

    public override string Street(TestDataRng rng) => TestDataPeopleRo.Street(rng);

    public override string CaveDescription(TestDataRng rng, PlannedCaveFacts cave) => TestDataTextRo.CaveDescription(rng, cave);

    public override string AreaDescription(TestDataRng rng, string name, string county) => TestDataTextRo.AreaDescription(rng, name, county);

    public override string LocationNotes(TestDataRng rng, string village, string valley) => TestDataTextRo.LocationNotes(rng, village, valley);

    public override string Footer(string tag) => TestDataTextRo.Footer(tag);

    public override string DocumentTitle(TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, int year) =>
        TestDataCorpusRo.DocumentTitle(rng, kind, caveOrPlace, year);

    public override string DocumentBody(
        TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, string massif, int year, IReadOnlyList<string> people) =>
        TestDataCorpusRo.DocumentBody(rng, kind, caveOrPlace, massif, year, people);

    public override string PhotoCaption(TestDataRng rng, string cave, string? chamber) => TestDataCorpusRo.PhotoCaption(rng, cave, chamber);

    public override string Comment(TestDataRng rng) => TestDataCorpusRo.Comment(rng);

    public override string AlbumTitle(TestDataRng rng, string cave, int year) => TestDataCorpusRo.AlbumTitle(rng, cave, year);

    public override string CabinetName(TestDataRng rng, string clubOrArea) => TestDataCorpusRo.CabinetName(rng, clubOrArea);
}

/// <summary>
/// The English pack: British-style cave names, English and Welsh people, and British karst regions.
/// </summary>
public sealed class TestDataPackEn : TestDataLanguagePack
{
    public static TestDataPackEn Instance { get; } = new();

    private TestDataPackEn()
    {
    }

    public override string Locale => TestDataLocales.English;

    public override CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("en-GB");

    public override IReadOnlyList<TestDataRegion> Regions => TestDataRegionsEn.All;

    public override IReadOnlyList<string> RockAges => TestDataRegionsEn.RockAges;

    public override TestDataPhrases Phrases => TestDataPhrasesEn.Instance;

    public override string CaveName(TestDataRng rng, string caveType, TestDataRegion region) => TestDataNamesEn.CaveName(rng, caveType, region);

    public override string OtherToponym(TestDataRng rng, TestDataRegion region) => TestDataNamesEn.OtherToponym(rng, region);

    public override string DistinctName(string name, ISet<string> taken, TestDataRng rng) => TestDataNamesEn.Distinct(name, taken, rng);

    public override string EntranceName(int index) => TestDataNamesEn.EntranceName(index);

    public override string HistoricPersonName(TestDataRng rng) => TestDataNamesEn.PersonName(rng);

    public override string ChamberName(TestDataRng rng) => TestDataCorpusEn.ChamberName(rng);

    public override IReadOnlyList<TestDataTown> Towns => TestDataPeopleEn.Towns;

    public override IReadOnlyList<TestDataGuestCountry> GuestCountries => TestDataPeopleEn.GuestCountries;

    public override IReadOnlyList<string> ShuffledClubQualifiers(TestDataRng rng) => TestDataPeopleEn.ShuffledQualifiers(rng);

    public override string ClubName(TestDataRng rng, string qualifier, string town) => TestDataPeopleEn.ClubName(rng, qualifier, town);

    public override string OrganisationName(TestDataRng rng, string qualifier) => TestDataPeopleEn.OrganisationName(rng, qualifier);

    public override string ClubDescription(TestDataRng rng, string name, string town, string massif, int founded) =>
        TestDataPeopleEn.ClubDescription(rng, name, town, massif, founded);

    public override string OrganisationDescription(string name) => TestDataPeopleEn.OrganisationDescription(name);

    public override TestDataPersonName Person(TestDataRng rng, double minorityShare) => TestDataPeopleEn.Person(rng, minorityShare);

    public override TestDataPersonName Guest(TestDataRng rng, TestDataGuestCountry country) => TestDataPeopleEn.Guest(rng, country);

    public override string Nickname(TestDataRng rng) => TestDataPeopleEn.Nickname(rng);

    public override string CaverNote(TestDataRng rng) => TestDataPeopleEn.CaverNote(rng);

    public override string Bio(TestDataRng rng) => TestDataPeopleEn.Bio(rng);

    public override string Street(TestDataRng rng) => TestDataPeopleEn.Street(rng);

    public override string CaveDescription(TestDataRng rng, PlannedCaveFacts cave) => TestDataTextEn.CaveDescription(rng, cave);

    public override string AreaDescription(TestDataRng rng, string name, string county) => TestDataTextEn.AreaDescription(rng, name, county);

    public override string LocationNotes(TestDataRng rng, string village, string valley) => TestDataTextEn.LocationNotes(rng, village, valley);

    public override string Footer(string tag) => TestDataTextEn.Footer(tag);

    public override string DocumentTitle(TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, int year) =>
        TestDataCorpusEn.DocumentTitle(rng, kind, caveOrPlace, year);

    public override string DocumentBody(
        TestDataRng rng, TestDataDocumentKind kind, string caveOrPlace, string massif, int year, IReadOnlyList<string> people) =>
        TestDataCorpusEn.DocumentBody(rng, kind, caveOrPlace, massif, year, people);

    public override string PhotoCaption(TestDataRng rng, string cave, string? chamber) => TestDataCorpusEn.PhotoCaption(rng, cave, chamber);

    public override string Comment(TestDataRng rng) => TestDataCorpusEn.Comment(rng);

    public override string AlbumTitle(TestDataRng rng, string cave, int year) => TestDataCorpusEn.AlbumTitle(rng, cave, year);

    public override string CabinetName(TestDataRng rng, string clubOrArea) => TestDataCorpusEn.CabinetName(rng, clubOrArea);
}

/// <summary>The language packs, found by a profile's locale.</summary>
public static class TestDataLanguagePacks
{
    public static IReadOnlyList<TestDataLanguagePack> All { get; } = [TestDataPackRo.Instance, TestDataPackEn.Instance];

    /// <summary>The pack for <paramref name="locale"/>; an unknown locale is a validation error, so this throws.</summary>
    public static TestDataLanguagePack For(string locale) =>
        All.FirstOrDefault(p => p.Locale == locale)
        ?? throw new ArgumentOutOfRangeException(nameof(locale), locale, "No test-data language pack has this locale.");
}
