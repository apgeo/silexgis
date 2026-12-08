// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// English naming for invented people and clubs. Towns are real, so a club reads as one of
/// somewhere; club names are invented in the usual British patterns, from qualifiers no real club
/// is known by, so a generated club is never mistaken for, or taken to speak for, a real one.
/// </summary>
public static class TestDataPeopleEn
{
    public static IReadOnlyList<TestDataTown> Towns { get; } =
    [
        new("Leeds", "West Yorkshire", -1.544, 53.797, "yorkshire-dales", 0.02, 10),
        new("Bristol", "Bristol", -2.588, 51.454, "mendip", 0.05, 9),
        new("Sheffield", "South Yorkshire", -1.470, 53.381, "peak-district", 0.02, 9),
        new("Cardiff", "Cardiff", -3.179, 51.482, "south-wales", 0.30, 8),
        new("Manchester", "Greater Manchester", -2.244, 53.480, "peak-district", 0.03, 8),
        new("Bradford", "West Yorkshire", -1.752, 53.794, "yorkshire-dales", 0.0, 6),
        new("Lancaster", "Lancashire", -2.801, 54.049, "yorkshire-dales", 0.02, 5),
        new("Swansea", "Swansea", -3.946, 51.620, "south-wales", 0.40, 5),
        new("Bath", "Somerset", -2.360, 51.381, "mendip", 0.03, 5),
        new("Nottingham", "Nottinghamshire", -1.150, 52.953, "peak-district", 0.02, 5),
        new("Belfast", "County Antrim", -5.930, 54.597, "fermanagh", 0.0, 4),
        new("Abergavenny", "Monmouthshire", -3.015, 51.821, "south-wales", 0.35, 3),
        new("Buxton", "Derbyshire", -1.910, 53.259, "peak-district", 0.0, 3),
        new("Skipton", "North Yorkshire", -2.016, 53.962, "yorkshire-dales", 0.0, 3),
        new("Wells", "Somerset", -2.645, 51.209, "mendip", 0.02, 3),
        new("Brecon", "Powys", -3.392, 51.947, "south-wales", 0.50, 2),
        new("Enniskillen", "County Fermanagh", -7.639, 54.345, "fermanagh", 0.0, 2),
        new("Kendal", "Cumbria", -2.747, 54.329, "yorkshire-dales", 0.0, 2),
        new("Matlock", "Derbyshire", -1.554, 53.137, "peak-district", 0.0, 2),
        new("Settle", "North Yorkshire", -2.276, 54.069, "yorkshire-dales", 0.0, 2),
    ];

    /// <summary>Qualifiers for invented club names; chosen so that none is a real club's.</summary>
    private static readonly string[] ClubQualifiers =
    [
        "Wet Rope", "Carbide Lamp", "Hidden Sump", "Black Sump", "Deep Echo", "Red Bat", "White Stalagmite",
        "Forgotten Passage", "Bottomless Shaft", "Stone Owl", "Tight Meander", "Hidden Lake", "Great Shakehole",
        "Silent Sink", "Fell Wind", "Steady Drip", "Living Karst", "Stone Shadow", "Long Rope", "Limestone Key",
        "Underground Star", "Water Thread", "Wet Stone", "Cave Eye", "Carbide Light", "High Aven", "Great Chamber",
        "Hidden Rising", "Stone Bell", "Waterway", "White Vault", "Lamp Beam", "Tight Squeeze", "Cave Bear",
        "Hidden Crystal", "Cold Mist", "Dark Road", "Deep Silence", "Underground River", "Hollow Hill",
        "Muddy Oversuit", "Rusty Ladder", "Last Pitch", "Low Crawl", "Boulder Choke",
    ];

    // {0} is the qualifier, {1} the town.
    private static readonly string[] ClubPatterns =
    [
        "{1} {0} Caving Club", "{1} {0} Caving Club", "{1} {0} Pothole Club", "{1} {0} Speleological Society",
        "{1} {0} Caving Group", "{0} Cave Club of {1}",
    ];

    private static readonly string[] OrganisationPatterns =
    [
        "{0} Cave Conservation Trust", "{0} Speleological League", "{0} Cave Rescue Association",
        "{0} Karst Studies Society", "{0} Federation of Caving Clubs",
    ];

    public static string ClubName(TestDataRng rng, string qualifier, string town)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, rng.Pick(ClubPatterns), qualifier, town);
    }

    public static string OrganisationName(TestDataRng rng, string qualifier)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, rng.Pick(OrganisationPatterns), qualifier);
    }

    /// <summary>The qualifiers in an order drawn from the run, so clubs of one run never share one.</summary>
    public static IReadOnlyList<string> ShuffledQualifiers(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var list = ClubQualifiers.ToArray();
        for (var i = list.Length - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    public static string ClubDescription(TestDataRng rng, string name, string town, string massif, int founded)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var area = TestDataTextEn.InSentence(massif);
        var focus = rng.Pick(
        [
            $"exploring and surveying the caves of {area}",
            $"exploring the potholes of {area} and diving their sumps",
            $"the systematic survey of the karst of {area}",
            $"cave conservation and the teaching of caving in {town}",
            $"the study of the cave fauna of {area}",
        ]);
        var extra = rng.Pick(
        [
            "It holds an exploration camp every year.",
            "It runs a beginners' course in caving every year.",
            "Its members have rigged dozens of potholes for surveying.",
            "It keeps an archive of every survey its members have drawn.",
            "It works with the local cave rescue team on rescue practices.",
        ]);
        return $"{name} is a club based in {town}, founded in {founded} and mainly concerned with {focus}. {extra}";
    }

    public static string OrganisationDescription(string name) =>
        $"{name} brings together members of several clubs for joint projects of karst research and conservation.";

    private static readonly string[] MaleGiven =
    [
        "James", "Daniel", "Matthew", "Andrew", "David", "Michael", "Christopher", "Paul", "Mark", "Simon",
        "Richard", "Stephen", "Peter", "Ian", "Neil", "Stuart", "Martin", "Jonathan", "Adam", "Luke",
        "Oliver", "George", "Jack", "Samuel", "Benjamin", "Joseph", "Edward", "Robert", "William", "Alexander",
        "Callum", "Liam", "Ryan", "Nathan", "Craig", "Philip", "Timothy", "Nicholas", "Patrick", "Duncan",
        "Colin", "Thomas",
    ];

    private static readonly string[] FemaleGiven =
    [
        "Emily", "Sarah", "Charlotte", "Hannah", "Rebecca", "Laura", "Emma", "Katie", "Rachel", "Helen",
        "Claire", "Louise", "Joanne", "Alison", "Catherine", "Elizabeth", "Victoria", "Lucy", "Sophie", "Jessica",
        "Amy", "Gemma", "Natalie", "Zoe", "Fiona", "Heather", "Jennifer", "Karen", "Susan", "Julie",
        "Anna", "Ruth",
    ];

    // Surnames of the caving regions rather than the country's commonest: with given names as
    // common as those above, the commonest surnames spell too many well-known people.
    private static readonly string[] Surnames =
    [
        "Metcalfe", "Hartley", "Holroyd", "Thackray", "Whitaker", "Booth", "Marsden", "Naylor", "Slater", "Hallam",
        "Bamford", "Barraclough", "Illingworth", "Tattersall", "Entwistle", "Haworth", "Ormerod", "Crowther", "Midgley", "Rushworth",
        "Dinsdale", "Alderson", "Fawcett", "Harker", "Capstick", "Lund", "Hebblethwaite", "Bickerstaff", "Longden", "Redfern",
        "Bowden", "Furness", "Wragg", "Stubbs", "Tordoff", "Wadsworth", "Ibbotson", "Lumb", "Mallinson", "Varley",
        "Oldroyd", "Dewhirst", "Cockcroft", "Fothergill", "Horsfall", "Jowett", "Kitching", "Normington", "Pawson", "Threlfall",
        "Womersley", "Yeadon", "Tucker", "Hobbs", "Coombs", "Vowles", "Durston", "Gadd", "Baber", "Tripp",
        "Weeks", "Loxton", "Puddy", "Tincknell", "Keevil", "Brimble", "Gillard", "Maggs", "Perrett", "Tovey",
        "Venn",
    ];

    private static readonly string[] WelshMaleGiven =
    [
        "Rhys", "Dafydd", "Huw", "Owain", "Gwilym", "Emyr", "Iwan", "Geraint", "Bryn", "Hywel", "Idris", "Tomos",
    ];

    private static readonly string[] WelshFemaleGiven =
    [
        "Carys", "Siân", "Bethan", "Cerys", "Rhian", "Nia", "Eleri", "Ffion", "Lowri", "Catrin",
    ];

    private static readonly string[] WelshSurnames =
    [
        "Jones", "Davies", "Evans", "Williams", "Roberts", "Lewis", "Hughes", "Morgan", "Griffiths", "Rees",
        "Jenkins", "Powell", "Pritchard", "Howells", "Probert", "Prosser", "Parry", "Meredith", "Watkins", "Beynon",
        "Llewellyn", "Bowen", "Bevan", "Pugh",
    ];

    private static readonly string[] Nicknames =
    [
        "Ginge", "Tiny", "Lofty", "Badger", "Mole", "Ratty", "Sparky", "Chalky", "Dusty", "Smudge",
        "Wiggy", "Spud", "Titch", "Bones", "Doc", "Prof", "Grandad", "Newt", "Ferret", "Whippet",
        "Gadget", "Slim", "Nobby", "Scoop", "Skip", "Womble",
    ];

    private static readonly string[] CaverNotes =
    [
        "Rope technique instructor.", "The club's photographer.", "Surveyor; works with a DistoX.",
        "Cave diver.", "The club's doctor.", "Looks after the club tackle.",
        "No longer goes underground, but keeps the club's archive.", "Organises the club's expedition camps.",
        "Cave rescue team member.", "Studies cave fauna.", "A regular of the digging team.", "Edits the club journal.",
    ];

    private static readonly string[] Bios =
    [
        "I have been going underground since I was a child; deep potholes are what I like best.",
        "Amateur surveyor. I would rather have a loop that closes well than a depth record.",
        "I photograph caves and the people who explore them.",
        "Weekend caver, climber the rest of the time.",
        "Interested in karst hydrology and dye tracing.",
        "I learnt rope technique on a club course and never stopped.",
        "A digger at heart: happiest with a bucket and a draught to follow.",
        "Came along for one trip with a university club and stayed for the surveying.",
    ];

    private static readonly string[] StreetNames =
    [
        "Stalactite Road", "Bat Lane", "Cavers' Close", "Karst Street", "Shakehole Lane", "Coldwell Road",
        "Swallet Lane", "Passage Row", "Gorge Road", "Lamp Street", "Rope Walk", "Limestone Terrace",
        "Flowstone Avenue", "Pothole Lane",
    ];

    public static IReadOnlyList<TestDataGuestCountry> GuestCountries { get; } =
    [
        new("Romania", "ro", "Europe/Bucharest",
            ["Ștefan", "Răzvan", "Ovidiu", "Mihai", "Andrei", "Bogdan"], ["Ioana", "Mădălina", "Anca", "Ruxandra"],
            ["Mureșan", "Crișan", "Bălan", "Rădulescu", "Tămaș", "Câmpean"], ["Cluj-Napoca", "Oradea", "Brașov"]),
        new("Poland", "en", "Europe/Warsaw",
            ["Piotr", "Tomasz", "Krzysztof", "Paweł", "Marek", "Jakub"], ["Agnieszka", "Katarzyna", "Magdalena", "Zofia"],
            ["Nowak", "Kowalski", "Wiśniewski", "Wójcik", "Kamiński", "Lewandowski"], ["Kraków", "Wrocław", "Katowice"]),
        new("Czechia", "en", "Europe/Prague",
            ["Jan", "Petr", "Tomáš", "Lukáš", "Martin"], ["Jana", "Lucie", "Kateřina", "Tereza"],
            ["Novák", "Svoboda", "Dvořák", "Černý", "Procházka"], ["Brno", "Prague", "Olomouc"]),
        new("France", "en", "Europe/Paris",
            ["Pierre", "Julien", "Nicolas", "Mathieu", "Antoine"], ["Claire", "Camille", "Sophie", "Élise"],
            ["Martin", "Bernard", "Dubois", "Moreau", "Laurent", "Lefèvre"], ["Grenoble", "Lyon", "Montpellier"]),
        new("Italy", "en", "Europe/Rome",
            ["Marco", "Luca", "Giovanni", "Alessandro", "Matteo"], ["Giulia", "Francesca", "Chiara", "Elena"],
            ["Rossi", "Russo", "Ferrari", "Esposito", "Bianchi", "Romano"], ["Trieste", "Turin", "Bologna"]),
        new("Germany", "en", "Europe/Berlin",
            ["Jürgen", "Matthias", "Florian", "Tobias", "Uwe"], ["Katrin", "Sabine", "Anja", "Franziska"],
            ["Schmidt", "Fischer", "Weber", "Wagner", "Hoffmann", "Schäfer"], ["Munich", "Stuttgart", "Nuremberg"]),
    ];

    /// <summary>A person's name: English, or Welsh at the share a town's clubs carry.</summary>
    public static TestDataPersonName Person(TestDataRng rng, double minorityShare)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var feminine = rng.Chance(0.3);
        if (minorityShare > 0 && rng.Chance(minorityShare))
        {
            return new TestDataPersonName(rng.Pick(feminine ? WelshFemaleGiven : WelshMaleGiven), rng.Pick(WelshSurnames), feminine);
        }

        return new TestDataPersonName(rng.Pick(feminine ? FemaleGiven : MaleGiven), rng.Pick(Surnames), feminine);
    }

    public static TestDataPersonName Guest(TestDataRng rng, TestDataGuestCountry country)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(country);
        var feminine = rng.Chance(0.3);
        return new TestDataPersonName(rng.Pick(feminine ? country.FemaleGiven : country.MaleGiven), rng.Pick(country.Surnames), feminine);
    }

    public static string Nickname(TestDataRng rng) => rng.Pick(Nicknames);

    public static string CaverNote(TestDataRng rng) => rng.Pick(CaverNotes);

    public static string Bio(TestDataRng rng) => rng.Pick(Bios);

    public static string Street(TestDataRng rng) => rng.Pick(StreetNames);
}
