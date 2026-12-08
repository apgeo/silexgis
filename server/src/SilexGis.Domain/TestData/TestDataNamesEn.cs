// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// English naming for invented caves, entrances and people, in the forms a British cave register
/// uses: something that tells the cave apart (an animal, a trade, a piece of ground, a person, the
/// village or the valley) and then the word for the kind of cave: Pot, Hole, Cave, Swallet, Rising.
/// The words for the ground follow the region's own speech, and in South Wales a share of the names
/// are Welsh, with the word for the kind of cave first.
/// </summary>
/// <remarks>
/// Every pool was read against the well-known caves of each region, and a word that would spell one
/// of them with any of the kind words was left out — which is why some obvious ones (Fox, Raven,
/// Giant's, Scar, Moss, Keld) are missing. Put a word back only after reading it the same way.
/// </remarks>
public static class TestDataNamesEn
{
    /// <summary>Whose speech a region's field and hill words come from.</summary>
    private enum Speech
    {
        Northern,
        Southern,
        Welsh,
        Ulster,
    }

    private static Speech SpeechOf(TestDataRegion region) => region.Code switch
    {
        "south-wales" => Speech.Welsh,
        "mendip" => Speech.Southern,
        "fermanagh" => Speech.Ulster,
        _ => Speech.Northern,
    };

    private static readonly string[] CaveWords = ["Cave", "Cave", "Cave", "Cave", "Hole", "Hole", "Cavern", "Sink", "Pot"];

    private static readonly string[] CaveWordsSouthern = ["Cave", "Cave", "Cave", "Swallet", "Swallet", "Swallet", "Hole", "Hole", "Cavern", "Sink"];

    private static readonly string[] PitWords = ["Pot", "Pot", "Pot", "Pot", "Shaft", "Pit", "Hole"];

    private static readonly string[] PitWordsSouthern = ["Pot", "Pot", "Shaft", "Shaft", "Pit", "Hole"];

    private static readonly string[] SpringWords = ["Rising", "Rising", "Rising", "Resurgence"];

    private static readonly string[] ShelterWords = ["Shelter", "Rock Shelter", "Scar Cave"];

    private static readonly string[] MineWords = ["Level", "Level", "Mine", "Mine", "Adit"];

    // A sough is a Derbyshire lead mine's drainage level, and is called that nowhere else.
    private static readonly string[] MineWordsPeak = ["Mine", "Mine", "Level", "Adit", "Sough"];

    private static IReadOnlyList<string> KindWords(string caveType, TestDataRegion region)
    {
        var southern = SpeechOf(region) == Speech.Southern;
        return caveType switch
        {
            "pit" => southern ? PitWordsSouthern : PitWords,
            "spring_cave" => SpringWords,
            "rock_shelter" => ShelterWords,
            "mine" => region.Code == "peak-district" ? MineWordsPeak : MineWords,
            _ => southern ? CaveWordsSouthern : CaveWords,
        };
    }

    /// <summary>Animals, trades and plants a cave is called after: "Stoat Hole", "Tinker's Pot".</summary>
    private static readonly string[] Namesakes =
    [
        "Stoat", "Hare", "Curlew", "Kestrel", "Wren", "Adder", "Boar", "Stag", "Wolf", "Lapwing", "Plover", "Dipper",
        "Ouzel", "Wheatear", "Buzzard", "Weasel", "Polecat", "Toad", "Newt", "Grayling", "Snipe", "Grouse", "Rook", "Swift",
        "Shepherd's", "Miller's", "Tinker's", "Pedlar's", "Parson's", "Quarryman's", "Drover's", "Smuggler's",
        "Cobbler's", "Tailor's", "Widow's", "Friar's", "Tanner's", "Packman's", "Gamekeeper's", "Chandler's",
        "Weaver's", "Thatcher's", "Sexton's", "Fiddler's",
        "Heather", "Bramble", "Gorse", "Foxglove", "Cowslip", "Bilberry", "Sedge", "Blackthorn", "Elder", "Holly",
    ];

    private static readonly string[] Adjectives =
    [
        "Long", "Low", "High", "Far", "Near", "Nether", "Over", "Black", "White", "Red", "Grey", "Green", "Cold",
        "Dry", "Wet", "Rough", "Great", "Little", "Old", "New", "Hollow", "Crooked", "Broken", "Hidden", "Blind",
        "Silent", "Bleak", "Stony",
    ];

    /// <summary>Pieces of ground as the Dales and the Peak call them; after an adjective: "Cold Rigg".</summary>
    private static readonly string[] GroundNorthern =
    [
        "Rigg", "Beck", "Syke", "Garth", "Thwaite", "Slack", "Hagg", "Greave", "Clough", "Holme", "Bield", "Brow",
        "Nab", "Pike", "Crag", "Dub", "Foss", "Mire", "Wham", "Hurst", "Knott", "Lathe", "Stile",
    ];

    /// <summary>The same for Somerset.</summary>
    private static readonly string[] GroundSouthern =
    [
        "Combe", "Batch", "Drove", "Mead", "Leaze", "Cleeve", "Slait", "Paddock", "Ham", "Linch", "Knap", "Wick",
        "Hay", "Sleight", "Furlong", "Pound", "Coppice", "Covert", "Barton", "Holt", "Acre", "Croft",
    ];

    /// <summary>The same for the north of Ireland.</summary>
    private static readonly string[] GroundUlster =
    [
        "Brae", "Glen", "Lough", "Bog", "Burn", "Knock", "Drum", "Cairn", "Carrick", "Rath", "Loanen", "Park",
        "Meadow", "Hill", "Bush", "Ford", "Fort", "Bawn", "Esker", "Thorn", "Whin", "Turbary",
    ];

    /// <summary>
    /// Welsh pieces of ground, whole: descriptive names of the kind every Welsh hillside has several
    /// of, so each is somewhere a farm's or a hill's name without being any one place's.
    /// </summary>
    private static readonly string[] GroundWelsh =
    [
        "Twyn y Garreg", "Blaen y Cwm", "Bryn Eithin", "Garn Lwyd", "Coed y Garreg", "Tyle Garw", "Cefn Brith",
        "Graig Wen", "Ffridd Isaf", "Nant Goch", "Carreg Hir", "Twyn y Niwl", "Pant yr Ysgyfarnog", "Pen y Waun",
        "Tan y Graig", "Blaen y Nant", "Waun Oer", "Bwlch y Gwynt", "Rhiw Serth", "Maes yr Onnen", "Llwyn Celyn",
        "Cefn y Bugail",
    ];

    /// <summary>Invented one-word places in the northern manner, for names like "Thackergill Pot".</summary>
    private static readonly string[] PlacesNorthern =
    [
        "Thackergill", "Skellergarth", "Wintersyke", "Hobberslack", "Corbygreave", "Ellerwham", "Rantergill",
        "Clattermire", "Tarnrigg", "Ottergreave", "Hollinslack", "Butterhagg", "Windlecarr", "Hawkswham",
        "Netherdub", "Fleetholme", "Gowkthwaite", "Stanghurst",
    ];

    /// <summary>The same in the Somerset manner.</summary>
    private static readonly string[] PlacesSouthern =
    [
        "Stonybatch", "Ashleaze", "Furzebatch", "Linchmead", "Hollowleaze", "Elmsleight", "Coldknap", "Emberdrove",
        "Wainsleight", "Pennyleaze", "Brockleaze", "Yarncombe",
    ];

    /// <summary>
    /// What stands between a village's name and the kind word, so that a generated name is never
    /// just "village + Cave": several real caves are called exactly that.
    /// </summary>
    private static readonly string[] VillageGround =
    [
        "Pasture", "Common", "Moor", "Allotment", "Lane End", "Wood", "Bank", "Heights", "Cow Close", "Sheepfold",
        "High Field", "Low Field", "Back Lane", "Top Barn", "Old Road", "Far Meadow", "Church Field", "Mill Lane",
    ];

    // {0} is the valley's name; never the bare name, for the same reason as with villages.
    private static readonly string[] ValleyParts = ["Upper {0}", "Lower {0}", "{0} Head", "{0} Side", "Far {0}"];

    private static readonly string[] Descriptions =
    [
        "Dripping", "Echoing", "Gusty", "Draughting", "Boulder", "Flowstone", "Moonmilk", "Calcite", "Pebble",
        "Chert", "Thundering", "Whispering", "Cobweb", "Lantern", "Tallow", "Antler", "Hailstone", "Cloudburst",
        "Lightning", "Rainbow", "Midnight", "Daybreak", "Twilight",
    ];

    private static readonly string[] Sizes = ["Great", "Little", "Old", "New", "Upper", "Lower", "Far", "Near"];

    private static readonly string[] Directions = ["East", "West", "North", "South"];

    /// <summary>Invented people a cave is called after, as a farm's or a digger's name sticks to one.</summary>
    private static readonly string[] Persons =
    [
        "Old Seth's", "Old Amos's", "Long Tom's", "Black Jem's", "Red Davy's", "Little Hannah's", "Old Meg's",
        "Tup Harry's", "Uncle Jabez's", "Granny Ruth's", "Young Ezra's", "Akrigg's", "Thwaite's", "Fawcett's",
        "Harker's", "Alderson's", "Dinsdale's", "Kilburn's", "Handley's",
    ];

    private static readonly string[] PersonsWelsh =
    [
        "Old Ifan's", "Dai Bach's", "Old Gwilym's", "Shoni's", "Old Rhys's", "Morgan's", "Prosser's", "Watkin's",
        "Gwynne's", "Bevan's", "Pugh's", "Probert's",
    ];

    /// <summary>Names old mining companies gave their workings.</summary>
    private static readonly string[] MineNames =
    [
        "Hard Bargain", "Fair Venture", "New Venture", "Patience", "Perseverance", "Friendship", "Brothers'",
        "Never Fear", "Cold Comfort", "Small Hopes", "No. 2", "No. 4",
    ];

    /// <summary>
    /// "Of the …" in Welsh, already mutated after the article, so each reads correctly after Ogof
    /// (cave), Pwll (pit) and Ffynnon (spring) alike: Ogof y Bugail, the shepherd's cave.
    /// </summary>
    private static readonly string[] WelshOfThe =
    [
        "y Bugail", "y Dylluan", "yr Ysgyfarnog", "y Mochyn Daear", "yr Hebog", "y Barcud", "y Carw", "y Glaw",
        "y Niwl", "yr Eira", "y Gof", "y Melinydd", "y Crwydryn", "y Porthmon", "yr Hen Ŵr", "y Lleuad", "y Sêr",
        "y Grug", "y Gelynnen", "y Dderwen", "y Fedwen", "y Garreg Wen", "y Nant Sych", "y Waun Wen", "y Ffermwr",
        "y Chwarelwr", "y Glöwr", "y Bwlch Gwyn", "y Cwm Tywyll", "y Tri Brawd", "y Ddwy Chwaer", "y Defaid",
        "yr Oen", "y Frân", "y Rhew", "y Mwsogl", "yr Eithin", "y Ddraig", "y Gaseg", "y Ceffyl", "y Tarw",
        "y Wiwer", "y Wenci", "yr Ehedydd", "y Gylfinir", "y Bioden", "yr Ywen", "y Gollen",
    ];

    /// <summary>Welsh adjectives as they stand after Ogof, a feminine noun: soft-mutated.</summary>
    private static readonly string[] WelshAfterOgof =
    [
        "Oer", "Wen", "Lwyd", "Hir", "Gudd", "Dywyll", "Laith", "Newydd", "Uchaf", "Isaf", "Arw", "Las", "Fain",
        "Gul", "Sych", "Wlyb", "Ddofn", "Serth", "Dawel", "Gron",
    ];

    /// <summary>The same adjectives after Pwll, a masculine noun: unmutated.</summary>
    private static readonly string[] WelshAfterPwll =
    [
        "Oer", "Gwyn", "Llwyd", "Hir", "Cudd", "Tywyll", "Llaith", "Newydd", "Uchaf", "Isaf", "Garw", "Cam",
        "Cul", "Sych", "Gwlyb", "Serth", "Tawel", "Crwn",
    ];

    private static readonly string[] WelshKindWords = ["Ogof ", "Pwll ", "Ffynnon "];

    private static readonly string[] Qualifiers = ["East", "West", "North", "South", "II"];

    private static readonly string[] QualifiersWelsh = ["Uchaf", "Isaf", "Newydd"];

    private const double WelshShare = 0.45;

    private static readonly string[] EntranceNames =
    [
        "Main Entrance", "Top Entrance", "Bottom Entrance", "Shaft Entrance", "Sink Entrance", "Dry Entrance",
        "Wet Entrance", "Fossil Entrance", "Window", "Back Door",
    ];

    /// <summary>A cave name for a cave of <paramref name="caveType"/> in <paramref name="region"/>.</summary>
    public static string CaveName(TestDataRng rng, string caveType, TestDataRegion region)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(region);
        var speech = SpeechOf(region);
        var type = TestDataVocabulary.CaveTypes.Contains(caveType) ? caveType : "cave";

        // Mines and shelters in Wales carry English names, as the industry's and the antiquaries' did.
        var takesWelsh = type is "cave" or "pit" or "spring_cave";
        if (speech == Speech.Welsh && takesWelsh && rng.Chance(WelshShare))
        {
            return WelshName(rng, type);
        }

        var kind = rng.Pick(KindWords(type, region));

        if (type == "mine")
        {
            return rng.Next(4) switch
            {
                0 => $"{rng.Pick(region.Villages)} {rng.Pick(VillageGround)} {kind}",
                1 => $"{Ground(rng, speech)} {kind}",
                2 => $"{Person(rng, speech)} {kind}",
                _ => $"{rng.Pick(MineNames)} {kind}",
            };
        }

        // "Cold Rigg East", with no kind word, is how registers name the pots of one piece of ground;
        // a rising or a shelter keeps its kind word, or nothing would say what it is.
        var byDirection = type is "cave" or "pit";
        var roll = rng.Next(100);
        return roll switch
        {
            < 24 => $"{rng.Pick(Namesakes)} {kind}",
            < 44 => $"{Ground(rng, speech)} {kind}",
            < 50 => $"{Ground(rng, speech)} {(byDirection ? rng.Pick(Directions) : kind)}",
            < 60 => $"{Place(rng, speech)} {kind}",
            < 70 => $"{rng.Pick(region.Villages)} {rng.Pick(VillageGround)} {kind}",
            < 77 => $"{ValleyPart(rng, region)} {kind}",
            < 85 => $"{Person(rng, speech)} {kind}",
            < 93 => $"{rng.Pick(Descriptions)} {kind}",
            _ => $"{rng.Pick(Sizes)} {rng.Pick(Namesakes)} {kind}",
        };
    }

    /// <summary>Another name for the same cave, as registers keep them: a local or an older name.</summary>
    public static string OtherToponym(TestDataRng rng, TestDataRegion region)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(region);
        var speech = SpeechOf(region);
        return rng.Next(3) switch
        {
            0 => speech == Speech.Welsh ? $"Ogof {rng.Pick(WelshOfThe)}" : $"{rng.Pick(Namesakes)} Hole",
            1 => $"{rng.Pick(region.Villages)} {rng.Pick(VillageGround)} Cave",
            _ => $"{Person(rng, speech)} Hole",
        };
    }

    /// <summary>
    /// Makes a name unique among those already given, the way registers do: by a qualifier or a
    /// number. A Welsh name takes Welsh qualifiers (Uchaf, upper; Isaf, lower; Newydd, new).
    /// </summary>
    public static string Distinct(string name, ISet<string> taken, TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);
        ArgumentNullException.ThrowIfNull(rng);
        if (taken.Add(name))
        {
            return name;
        }

        var qualifiers = WelshKindWords.Any(w => name.StartsWith(w, StringComparison.Ordinal)) ? QualifiersWelsh : Qualifiers;

        // A name that already ends in one of them ("Cold Rigg East", "Pwll Uchaf") goes straight to a number.
        if (!qualifiers.Any(q => name.EndsWith(" " + q, StringComparison.Ordinal)))
        {
            foreach (var qualifier in qualifiers)
            {
                var candidate = $"{name} {qualifier}";
                if (taken.Add(candidate))
                {
                    return candidate;
                }
            }
        }

        for (var n = 2; ; n++)
        {
            var candidate = $"{name} {n}";
            if (taken.Add(candidate))
            {
                return candidate;
            }
        }
    }

    public static string EntranceName(int index) =>
        index < EntranceNames.Length ? EntranceNames[index] : $"Entrance {index + 1}";

    // Given names of the generations that found most of the caves a register holds.
    private static readonly string[] MaleGiven =
    [
        "Arthur", "Harold", "Ernest", "Albert", "Walter", "Stanley", "Reginald", "Cyril", "Norman", "Leonard",
        "Frank", "George", "Wilfred", "Percy", "Herbert", "Sidney", "Clifford", "Dennis", "Kenneth", "Ronald",
        "Gordon", "Donald", "Roy", "Eric", "Geoffrey", "Raymond", "Derek", "Brian", "Alan", "Trevor", "Graham",
    ];

    private static readonly string[] FemaleGiven =
    [
        "Mabel", "Edith", "Doris", "Winifred", "Ethel", "Marjorie", "Dorothy", "Phyllis", "Joan", "Beryl",
        "Audrey", "Hilda", "Margaret", "Kathleen", "Eileen", "Barbara", "Jean", "Sheila", "Patricia", "Brenda",
        "Maureen", "Pauline",
    ];

    private static readonly string[] Surnames =
    [
        "Ackroyd", "Thackray", "Holroyd", "Hebblethwaite", "Metcalfe", "Dinsdale", "Alderson", "Fawcett", "Harker",
        "Capstick", "Lund", "Whitaker", "Greenwood", "Hartley", "Rushworth", "Midgley", "Barraclough",
        "Booth", "Hirst", "Crowther", "Naylor", "Tattersall", "Entwistle", "Haworth", "Ormerod", "Bickerstaff",
        "Bamford", "Hallam", "Furness", "Wragg", "Longden", "Redfern", "Stubbs", "Wadsworth", "Fothergill",
        "Bowden", "Vowles", "Tucker", "Gadd", "Weeks", "Durston", "Chivers", "Hobbs", "Coombs", "Baber", "Tripp",
        "Rees", "Pritchard", "Howells", "Probert", "Prosser", "Meredith", "Watkins", "Beynon", "Bowen", "Pugh",
    ];

    /// <summary>A plausible British full name of an earlier generation, given name first.</summary>
    public static string PersonName(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var given = rng.Chance(0.3) ? rng.Pick(FemaleGiven) : rng.Pick(MaleGiven);
        return $"{given} {rng.Pick(Surnames)}";
    }

    private static string WelshName(TestDataRng rng, string type) => type switch
    {
        "pit" => rng.Chance(0.5) ? $"Pwll {rng.Pick(WelshOfThe)}" : $"Pwll {rng.Pick(WelshAfterPwll)}",
        "spring_cave" => $"Ffynnon {rng.Pick(WelshOfThe)}",
        _ => rng.Next(10) switch
        {
            < 6 => $"Ogof {rng.Pick(WelshOfThe)}",
            < 8 => $"Ogof {rng.Pick(WelshAfterOgof)}",
            _ => $"Ogof {rng.Pick(GroundWelsh)}",
        },
    };

    /// <summary>A piece of ground in the region's speech: "Cold Rigg", "Long Leaze", "Black Lough", "Graig Wen".</summary>
    private static string Ground(TestDataRng rng, Speech speech) => speech switch
    {
        Speech.Welsh => rng.Pick(GroundWelsh),
        Speech.Southern => $"{rng.Pick(Adjectives)} {rng.Pick(GroundSouthern)}",
        Speech.Ulster => $"{rng.Pick(Adjectives)} {rng.Pick(GroundUlster)}",
        _ => $"{rng.Pick(Adjectives)} {rng.Pick(GroundNorthern)}",
    };

    /// <summary>An invented one-word place where the region's speech has a pool of them, else a piece of ground.</summary>
    private static string Place(TestDataRng rng, Speech speech) => speech switch
    {
        Speech.Northern => rng.Pick(PlacesNorthern),
        Speech.Southern => rng.Pick(PlacesSouthern),
        _ => Ground(rng, speech),
    };

    private static string Person(TestDataRng rng, Speech speech) =>
        rng.Pick(speech == Speech.Welsh ? PersonsWelsh : Persons);

    private static string ValleyPart(TestDataRng rng, TestDataRegion region) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, rng.Pick(ValleyParts), rng.Pick(region.Valleys));
}
