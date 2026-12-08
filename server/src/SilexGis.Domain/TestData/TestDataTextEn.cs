// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.TestData;

/// <summary>
/// English descriptive text for invented caves and areas, assembled from sentences that take the
/// cave's own numbers, so the text agrees with the fields beside it.
/// </summary>
public static class TestDataTextEn
{
    public static string CaveDescription(TestDataRng rng, PlannedCaveFacts cave)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(cave);
        var parts = new List<string>();

        // The valley where the cave has one; otherwise the massif, worded so that it reads after "in".
        var place = cave.Valley ?? $"the karst of {InSentence(cave.Massif)}";
        var shelter = cave.CaveTypeCode == "rock_shelter";

        parts.Add(cave.CaveTypeCode switch
        {
            "pit" => rng.Pick(
            [
                $"Pothole with an entrance {rng.Between(1, 6)} × {rng.Between(1, 4)} m across, {(cave.Valley is null ? "in" : rng.Pick(Positions))} {place}.",
                $"The shaft opens at the edge of a shakehole, below a limestone step, at {M(cave.Altitude)} above sea level.",
            ]),
            "spring_cave" => $"Permanent rising at the foot of the hillside, with a flow estimated at {rng.Between(5, 120)} l/s in wet weather.",
            "rock_shelter" => $"Rock shelter {rng.Between(4, 18)} m wide, long used by shepherds.",
            "mine" => "Old mine level driven in limestone, with traces of working and abandoned tubs.",
            _ => rng.Pick(
            [
                $"Cave in {place}, about {rng.Between(10, 120)} m above the valley floor.",
                $"The {rng.Pick(Shapes)} entrance lies at the foot of a limestone scar, at {M(cave.Altitude)} above sea level.",
                $"The cave opens in a wide shakehole, {rng.Between(200, 1500)} m from the nearest track.",
            ]),
        });

        if (cave.Length is { } length && !shelter)
        {
            parts.Add(cave.CaveTypeCode == "pit"
                ? $"The main pitch drops {M(cave.Depth)}; from its foot a narrow meander leads on, choked after {rng.Between(5, 60)} m. The total surveyed length is {M(length)}."
                : $"The main passage, {rng.Pick(Sections)}, has been surveyed for {M(length)}, with a vertical range of {M(cave.Depth)}.");
        }

        // A shelter a few metres deep has no stream to speak of.
        if (!shelter && rng.Chance(0.6))
        {
            parts.Add(rng.Pick(Hydrology));
        }

        if (rng.Chance(0.5))
        {
            parts.Add(rng.Pick(Fauna));
        }

        if (cave.Ongoing)
        {
            parts.Add(shelter
                ? "Work continues: the floor deposits have not yet been dug to bedrock."
                : rng.Pick(
                [
                    "Exploration continues: at the end of the streamway the draught points to a way on.",
                    "An unclimbed aven in the final chamber is the objective of the next trip.",
                    "The terminal sump has not yet been dived.",
                ]));
        }

        return string.Join(" ", parts);
    }

    public static string AreaDescription(TestDataRng rng, string name, string county)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return rng.Pick(
        [
            $"{name}: karst area in {county}, with shakeholes, sinks and risings.",
            $"{name}, a limestone plateau with many shakeholes lined up along the main joints ({county}).",
            $"Karst area ({name}) outlined from the geological map, {county}.",
        ]);
    }

    public static string LocationNotes(TestDataRng rng, string village, string valley)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return rng.Pick(
        [
            $"From {village} go up {valley} for about {rng.Between(2, 9)} km, then take the waymarked path as far as the ruined barn; the entrance is {rng.Between(50, 400)} m to the north-east.",
            $"Reached from {village} by the track up {valley}; from the gate, {rng.Between(20, 90)} minutes on foot.",
            $"Start from {village}; from the col above {valley}, drop into the large shakehole. The entrance is on its western side.",
        ]);
    }

    /// <summary>The line every generated description ends with, so nobody takes it for a real register entry.</summary>
    public static string Footer(string tag) => $"— Automatically generated test data ({tag}).";

    /// <summary>
    /// An area's name as it stands inside a sentence: names that end in a common noun take the
    /// article ("the Yorkshire Dales", "the Peak District"), the others do not ("Cuilcagh Mountain").
    /// </summary>
    internal static string InSentence(string area)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (area.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            return area;
        }

        return TakesArticle.Any(ending => area.EndsWith(ending, StringComparison.Ordinal)) ? $"the {area}" : area;
    }

    private static string M(decimal? metres) =>
        metres is { } m ? string.Create(CultureInfo.InvariantCulture, $"{m:0.#} m") : "— m";

    private static string M(double metres) => string.Create(CultureInfo.InvariantCulture, $"{metres:0.#} m");

    private static readonly string[] TakesArticle =
    [
        " Dales", " Hills", " District", " Beacons", " Mountains", " Moors", " Fells", " Peak", " Pennines", " Wolds", " Downs",
    ];

    // Each ends in the preposition the place's name follows.
    private static readonly string[] Positions =
    [
        "on the eastern side of", "on the western side of", "on the ridge above", "on the floor of", "at the plateau edge above",
    ];

    private static readonly string[] Shapes = ["triangular", "oval", "window-like", "wide arched", "rift-like"];

    private static readonly string[] Sections =
    [
        "a phreatic tube", "a canyon", "keyhole-shaped in section", "a low bedding plane", "a tall rift",
    ];

    private static readonly string[] Hydrology =
    [
        "A stream runs through the lower series and is lost in a sump.",
        "The passage is fossil; water appears only as drips in the main chamber.",
        "In flood the entrance acts as a sink and takes the water of the shakehole.",
        "Dye tracing with fluorescein has shown that the cave's water reappears at the rising in the valley.",
        "A small inlet joins from the left and the combined stream sinks among boulders.",
    ];

    private static readonly string[] Fauna =
    [
        "A colony of a few hundred bats uses the cave as a roost.",
        "Amphipods (Niphargus) have been seen in the pools.",
        "Bones of brown bear and other Pleistocene animals have been found in the floor deposits.",
        "The land fauna includes springtails and the cave spider Meta menardi.",
        "Herald moths shelter in the roof a short way in from the entrance.",
    ];
}
