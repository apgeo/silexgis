// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;

namespace SilexGis.Domain.TestData;

/// <summary>
/// The awkward rows real registers hold and a generator's tidy data never does, laid over a few
/// planned rows so every screen meets them: a cave name far longer than a register's, a description
/// tens of thousands of characters long with emoji and every Romanian diacritic, a cave with no
/// optional field filled in, a caver whose name has an apostrophe and a hyphen, a trip whose title
/// carries emoji. The same rows are chosen for the same plan every time.
/// </summary>
/// <remarks>
/// The awkward texts stay Romanian in every language pack: diacritics are the point of them, and
/// an English run needs its screens tested against them as much as a Romanian one does.
/// </remarks>
public static class TestDataEdgeCases
{
    /// <summary>
    /// How long the long name is: far longer than any register name, yet short enough that the
    /// titles and file names made from it ("Planul …", "Note de cartare — … (1998)") still fit.
    /// </summary>
    public const int LongestName = 160;

    public const string LongName =
        "Peștera cu Numele Cel Mai Lung din Registru — Șura Mare de sub Țancurile Înalte ale Văii Seci, "
        + "unde Apele se Pierd sub Grohotiș și Ies la Lumină abia la Izbucul din Poiana Ursului, după Ploi Mari";

    public const string AwkwardCaverName = "Ana-Maria D'Ascoli-Țepeș";

    public const string EmojiTitle = "Tură de explorare 🦇🔦 — sifon depășit ✅";

    public static (IReadOnlyList<PlannedCave> Caves, TestDataPeoplePlan People, TestDataActivityPlan Activity) Apply(
        IReadOnlyList<PlannedCave> caves, TestDataPeoplePlan people, TestDataActivityPlan activity, TestDataMarkingProfile marking, TestDataLanguagePack pack)
    {
        ArgumentNullException.ThrowIfNull(caves);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(marking);
        ArgumentNullException.ThrowIfNull(pack);
        var edited = caves.ToList();
        if (edited.Count >= 3)
        {
            edited[0] = edited[0] with { Name = LongName.Length > LongestName ? LongName[..LongestName].TrimEnd() : LongName };
            edited[1] = edited[1] with { Description = LongDescription(edited[1].Name, marking, pack) };
            edited[2] = edited[2] with
            {
                OtherToponyms = null,
                Website = null,
                Valley = null,
                TributaryRiver = null,
                ClosestAddress = null,
                LandRegistryNumber = null,
                LocationNotes = null,
                RockAge = null,
                Discoverer = null,
                DiscoveryDate = null,
                ProtectionClass = null,
            };
        }

        var cavers = people.Cavers.ToList();
        var roster = cavers.FindLastIndex(c => c.Account is null);
        if (roster >= 0)
        {
            cavers[roster] = cavers[roster] with { FullName = AwkwardCaverName, ShortName = "Ana-Maria D'A." };
        }

        var trips = activity.Trips.ToList();
        var past = trips.FindIndex(t => !t.Future && !t.Deleted);
        if (past >= 0)
        {
            trips[past] = trips[past] with { Title = EmojiTitle };
        }

        return (edited, people with { Cavers = cavers }, activity with { Trips = trips });
    }

    /// <summary>About thirty thousand characters: every diacritic, emoji, a long unbroken word, lines of every length.</summary>
    private static string LongDescription(string caveName, TestDataMarkingProfile marking, TestDataLanguagePack pack)
    {
        var text = new StringBuilder();
        text.Append(caveName).Append(" — descriere foarte lungă, păstrată întreagă din jurnalele clubului.\n\n");
        for (var i = 1; text.Length < 30_000; i++)
        {
            text.Append("Tura ").Append(i).Append(": am coborât puțul de la intrare, am trecut strâmtoarea „Șarpelui” și am ajuns în sala cu ")
                .Append("stalagmite, unde apa picură încet 💧. Ăsta e un rând cu toate diacriticele: ă â î ș ț Ă Â Î Ș Ț.\n");
            if (i % 25 == 0)
            {
                text.Append("Cuvântfărăspațiicarenuseîmparteniciodatăpeunrândșitrebuiesăîncapăoricum").Append('\n');
            }
        }

        return pack.Mark(text.ToString(), marking);
    }
}
