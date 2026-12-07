// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// The English pack's regions: karst areas of Britain and of the north of Ireland. As in every
/// pack, the outline, the names around it (villages, valleys, rivers, county, catchment) and the
/// rock are those of the real place and the caves are not. Outlines are drawn by hand and
/// approximate; basin codes are invented, since no British register numbers caves by catchment.
/// </summary>
public static class TestDataRegionsEn
{
    public static IReadOnlyList<TestDataRegion> All { get; } =
    [
        // The western Dales: Leck Fell, Kingsdale and the Ingleborough plateaux. Most of this
        // ground drains west to the Lune by the Greta and the Wenning; only the Ribblesdale flank
        // goes to the Ribble.
        new("yorkshire-dales", TestDataLocales.English, "Yorkshire Dales", "North Yorkshire", "River Lune", "LUN",
            -2.56, 54.09, -2.25, 54.25, 180, 680, [60, 150],
            new Dictionary<string, int> { ["limestone"] = 95, ["sandstone"] = 3, ["other"] = 2 },
            [
                new("Leck Fell", -2.525, 54.195, -2.475, 54.22),
                new("Kingsdale", -2.47, 54.172, -2.425, 54.212),
                new("Ingleborough", -2.42, 54.13, -2.35, 54.18),
            ],
            ["Ingleton", "Clapham", "Austwick", "Horton in Ribblesdale", "Chapel-le-Dale", "Selside", "Thornton in Lonsdale", "Newby"],
            ["Kingsdale", "Chapel-le-Dale", "Ribblesdale", "Crummackdale", "Clapdale", "Ease Gill"],
            ["River Greta", "River Twiss", "River Doe", "River Ribble"]),

        // Central and western Mendip, from Burrington Combe to the scarp above Westbury.
        new("mendip", TestDataLocales.English, "Mendip Hills", "Somerset", "River Axe", "AXE",
            -2.83, 51.215, -2.59, 51.345, 80, 320, [10, 100],
            new Dictionary<string, int> { ["limestone"] = 80, ["conglomerate"] = 12, ["dolomite"] = 5, ["sandstone"] = 1, ["other"] = 2 },
            [
                new("Priddy", -2.71, 51.245, -2.65, 51.275),
                new("Charterhouse", -2.75, 51.285, -2.69, 51.312),
                new("Burrington Combe", -2.775, 51.312, -2.725, 51.332),
            ],
            ["Priddy", "Charterhouse", "Cheddar", "Burrington", "Westbury-sub-Mendip", "Rodney Stoke", "Draycott", "Shipham"],
            ["Burrington Combe", "Cheddar Gorge", "Ebbor Gorge", "Velvet Bottom", "Harptree Combe"],
            ["River Axe", "Cheddar Yeo", "River Chew", "Congresbury Yeo"]),

        // The north crop of the South Wales coalfield above the Usk: Mynydd Llangatwg, Mynydd
        // Llangynidr and the Clydach Gorge.
        new("south-wales", TestDataLocales.English, "Brecon Beacons", "Powys", "River Usk", "USK",
            -3.35, 51.775, -3.07, 51.885, 150, 550, [70, 160],
            new Dictionary<string, int> { ["limestone"] = 82, ["dolomite"] = 10, ["sandstone"] = 6, ["other"] = 2 },
            [
                new("Mynydd Llangatwg", -3.225, 51.815, -3.155, 51.845),
                new("Mynydd Llangynidr", -3.31, 51.81, -3.235, 51.845),
                new("Clydach Gorge", -3.165, 51.798, -3.115, 51.815),
            ],
            ["Llangattock", "Crickhowell", "Llangynidr", "Brynmawr", "Gilwern", "Clydach", "Trefil", "Beaufort"],
            ["Clydach Gorge", "Dyffryn Crawnon", "Cwm Cleisfer", "Cwm Onneu"],
            ["River Usk", "River Clydach", "Afon Crawnon", "Nant Onneu"]),

        // The northern White Peak: Castleton, Eldon Hill and Bradwell Moor, east to Middleton Dale.
        // The toadstones (basalt lavas in the limestone) are the "volcanic" share.
        new("peak-district", TestDataLocales.English, "Peak District", "Derbyshire", "River Derwent", "DER",
            -1.88, 53.25, -1.63, 53.36, 160, 470, [75, 165],
            new Dictionary<string, int> { ["limestone"] = 88, ["volcanic"] = 5, ["dolomite"] = 4, ["other"] = 3 },
            [
                new("Castleton", -1.81, 53.325, -1.75, 53.345),
                new("Eldon Hill", -1.85, 53.305, -1.812, 53.335),
                new("Middleton Dale", -1.70, 53.268, -1.655, 53.288),
            ],
            ["Castleton", "Bradwell", "Peak Forest", "Eyam", "Stoney Middleton", "Tideswell", "Great Hucklow", "Foolow"],
            ["Cave Dale", "Bradwell Dale", "Middleton Dale", "Perry Dale", "Coombs Dale", "Dam Dale"],
            ["River Noe", "Peakshole Water", "River Derwent", "River Wye"]),

        // The Marlbank and the northern slopes of Cuilcagh, kept on the Fermanagh side of the border.
        new("fermanagh", TestDataLocales.English, "Cuilcagh Mountain", "County Fermanagh", "River Erne", "ERN",
            -7.88, 54.218, -7.68, 54.285, 70, 420, [20, 110],
            new Dictionary<string, int> { ["limestone"] = 90, ["sandstone"] = 5, ["dolomite"] = 2, ["other"] = 3 },
            [
                new("Marlbank", -7.865, 54.24, -7.80, 54.272),
                new("Florencecourt", -7.77, 54.235, -7.71, 54.265),
            ],
            ["Florencecourt", "Belcoo", "Kinawley", "Letterbreen", "Bellanaleck", "Arney"],
            ["Cladagh Glen", "Legacurragh", "Monastir Gorge"],
            ["Cladagh River", "Owenbrean River", "Sruh Croppa River", "Aghinrawn River"]),
    ];

    /// <summary>Geological ages a karst rock in these regions is plausibly given.</summary>
    public static IReadOnlyList<string> RockAges { get; } =
    [
        "Carboniferous (Dinantian)", "Lower Carboniferous", "Viséan", "Tournaisian", "Asbian", "Holkerian",
        "Arundian", "Brigantian", "Chadian", "Namurian", "Triassic (Dolomitic Conglomerate)",
    ];
}
