// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using NetTopologySuite.Geometries;

namespace SilexGis.Infrastructure.Documents;

/// <summary>
/// The words a generated write-up says by itself, whichever write-up it is — a trip's or a
/// camp's — and whatever layout it is printed in.
/// </summary>
/// <remarks>
/// <para>
/// A heading, or the name before a value, stands in the layout, and a club writes its layout in
/// the language it circulates in. What is here cannot be reached that way: the line saying the
/// write-up is a draft, the lines saying whose reading it states, a count of people, the warning
/// welded to a drawn position. Both sets are written side by side, so that a line added to one is
/// a line missing from the other at a glance.
/// </para>
/// <para>
/// A language is a way of saying something and never a thing said. Every line below states in one
/// language exactly what it states in the other, the warnings above all: a reader told less in one
/// of them would take a shortfall for the whole, and a reader told more would learn from the
/// language what the document keeps back. So nothing here is chosen by who is reading, and no
/// wording is given anything the English one is not.
/// </para>
/// </remarks>
public sealed record WriteUpWording
{
    private bool RomanianCounts { get; init; }

    public required string Draft { get; init; }

    public required string Yes { get; init; }

    public required string No { get; init; }

    public required string Observations { get; init; }

    public required string Logistics { get; init; }

    public required string Safety { get; init; }

    public required string Results { get; init; }

    /// <summary>Under a map picture: {0} is who it was drawn for, {1} the day.</summary>
    public required string MapCaption { get; init; }

    /// <summary>Stands for {0} above when nothing names the person.</summary>
    public required string MapReaderUnnamed { get; init; }

    /// <summary>Above a trip's photographs: whose reading they are.</summary>
    public required string TripPhotographs { get; init; }

    /// <summary>Above a camp's photographs: whose reading they are.</summary>
    public required string CampPhotographs { get; init; }

    /// <summary>Above a camp's trips: whose reading they are.</summary>
    public required string CampTrips { get; init; }

    /// <summary>Above what a camp's trips wrote: whose reading it is.</summary>
    public required string CampAccounts { get; init; }

    /// <summary>What a trip's sketch discloses, printed inside the same value as the position.</summary>
    public required string SketchWarning { get; init; }

    /// <summary>What a meeting point discloses, printed inside the same value as the position.</summary>
    public required string MeetingWarning { get; init; }

    /// <summary>What a camp's working area is, printed inside the same value as the position.</summary>
    public required string AreaWarning { get; init; }

    /// <summary>Printed instead of any of the three above when the position is not the drawn one.</summary>
    public required string ApproximateWarning { get; init; }

    /// <summary>A drawn shape: {0} its kind, {1} how many positions, {2} and {3} its centre.</summary>
    public required string Shape { get; init; }

    public required string West { get; init; }

    /// <summary>
    /// A stay nobody has recorded the end of: {0} is its first day. Not "still there", which the
    /// camp's page says: a page is read today, and a document is still read years after the camp.
    /// </summary>
    public required string NoLastDay { get; init; }

    /// <summary>One, a few and many of each thing counted; "{0}" is the number.</summary>
    private (string One, string Few, string Many) PeopleForms { get; init; }

    private (string One, string Few, string Many) TripForms { get; init; }

    private (string One, string Few, string Many) DayForms { get; init; }

    private (string One, string Few, string Many) CavesNotShownForms { get; init; }

    /// <summary>What each kind of shape is called; null calls it by its technical name.</summary>
    private IReadOnlyDictionary<string, string>? ShapeKinds { get; init; }

    public string People(int count) => Counted(count, PeopleForms);

    public string Trips(int count) => Counted(count, TripForms);

    public string Days(int count) => Counted(count, DayForms);

    /// <summary>
    /// How many caves the reading was not given — the number and nothing else about them.
    /// </summary>
    public string CavesNotShown(int count) => Counted(count, CavesNotShownForms);

    /// <summary>A drawn shape written down, with what it discloses said in the same breath.</summary>
    public string Position(Geometry shape, string warning)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var centre = shape.Centroid;
        var described = string.Format(
            CultureInfo.InvariantCulture,
            Shape,
            ShapeKinds?.GetValueOrDefault(shape.GeometryType) ?? shape.GeometryType,
            shape.NumPoints,
            string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(centre.Y):F5}° {(centre.Y >= 0 ? "N" : "S")}"),
            string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(centre.X):F5}° {(centre.X >= 0 ? "E" : West)}"));
        return $"{described}. {warning}";
    }

    /// <summary>
    /// Romanian puts "de" between the number and the noun from twenty on, except where the last
    /// two digits are one to nineteen. English has no use for the difference.
    /// </summary>
    private string Counted(int count, (string One, string Few, string Many) forms)
    {
        var tail = Math.Abs(count) % 100;
        var form = count == 1 ? forms.One
            : RomanianCounts && count != 0 && tail is 0 or > 19 ? forms.Many
            : forms.Few;
        return string.Format(CultureInfo.InvariantCulture, form, count);
    }

    public static WriteUpWording English { get; } = new()
    {
        Draft = "Draft — this write-up has not been published.",
        Yes = "Yes",
        No = "No",
        Observations = "Observations",
        Logistics = "Logistics",
        Safety = "Safety",
        Results = "Results",
        MapCaption = "Map as shown to {0} on {1} (UTC); positions as this reader may see them.",
        MapReaderUnnamed = "the person who produced this document",
        TripPhotographs = "These are the photographs filed against this trip that the person who produced "
            + "this document may read; somebody else may be able to see more of them.",
        CampPhotographs = "These are the photographs filed against this camp's trips that the person who "
            + "produced this document may read; somebody else may be able to see more of them.",
        CampTrips = "These are the trips gathered into this camp that the person who produced this "
            + "document may read; somebody else may be able to see more of them.",
        CampAccounts = "What each trip wrote about itself, for the trips gathered into this camp that the "
            + "person who produced this document may read; somebody else may be able to see more.",
        SketchWarning = "Everyone who may read this trip sees a line or an area exactly as drawn; a point "
            + "is exact only for readers who may see exactly where the caves are.",
        MeetingWarning = "This position is exact only for readers who may see exactly where the caves are; "
            + "a way in drawn as a line is exact for everyone who may read this trip.",
        AreaWarning = "This is where the camp worked, drawn on its own plan, and it says nothing about "
            + "where the caves it names are. Everyone who may read this camp sees an area exactly as "
            + "drawn; a point is exact only for readers who may see exactly where the caves are.",
        ApproximateWarning = "This position is approximate, moved to a coarse grid: the exact one is shown "
            + "only to readers who may see exactly where the caves are.",
        Shape = "{0} of {1} position(s), centred on {2}, {3}",
        West = "W",
        NoLastDay = "from {0}, no last day recorded",
        PeopleForms = ("1 person", "{0} people", "{0} people"),
        TripForms = ("1 trip", "{0} trips", "{0} trips"),
        DayForms = ("1 day", "{0} days", "{0} days"),
        CavesNotShownForms = ("1 cave not shown to you", "{0} caves not shown to you", "{0} caves not shown to you"),
    };

    public static WriteUpWording Romanian { get; } = new()
    {
        RomanianCounts = true,
        Draft = "Ciornă — acest raport nu a fost publicat.",
        Yes = "Da",
        No = "Nu",
        Observations = "Observații",
        Logistics = "Logistică",
        Safety = "Siguranță",
        Results = "Rezultate",
        MapCaption = "Harta așa cum i-a fost arătată cititorului {0} pe {1} (UTC); pozițiile sunt cele pe "
            + "care acest cititor le poate vedea.",
        MapReaderUnnamed = "care a produs acest document",
        TripPhotographs = "Acestea sunt fotografiile atașate acestei ture pe care le poate citi persoana care "
            + "a produs acest document; altcineva ar putea vedea mai multe dintre ele.",
        CampPhotographs = "Acestea sunt fotografiile atașate turelor acestei tabere pe care le poate citi "
            + "persoana care a produs acest document; altcineva ar putea vedea mai multe dintre ele.",
        CampTrips = "Acestea sunt turele adunate în această tabără pe care le poate citi persoana care a "
            + "produs acest document; altcineva ar putea vedea mai multe dintre ele.",
        CampAccounts = "Ce a scris fiecare tură despre ea însăși, pentru turele adunate în această tabără pe "
            + "care le poate citi persoana care a produs acest document; altcineva ar putea vedea mai mult.",
        SketchWarning = "Oricine poate citi această tură vede o linie sau o zonă exact așa cum a fost "
            + "desenată; un punct este exact doar pentru cine poate vedea exact unde sunt peșterile.",
        MeetingWarning = "Poziția este exactă doar pentru cine poate vedea exact unde sunt peșterile; o cale "
            + "de acces desenată ca linie este exactă pentru oricine poate citi această tură.",
        AreaWarning = "Aici a lucrat tabăra, așa cum e desenat pe planul ei, și nu spune nimic despre locul "
            + "în care se află peșterile pe care le numește. Oricine poate citi această tabără vede o zonă "
            + "exact așa cum a fost desenată; un punct este exact doar pentru cine poate vedea exact unde "
            + "sunt peșterile.",
        ApproximateWarning = "Poziția este aproximativă, mutată pe o grilă grosieră: cea exactă este arătată "
            + "doar celor care pot vedea exact unde sunt peșterile.",
        Shape = "{0}, poziții: {1}, cu centrul la {2}, {3}",
        West = "V",
        NoLastDay = "din {0}, ultima zi nu este înregistrată",
        PeopleForms = ("1 persoană", "{0} persoane", "{0} de persoane"),
        TripForms = ("1 tură", "{0} ture", "{0} de ture"),
        DayForms = ("1 zi", "{0} zile", "{0} de zile"),
        CavesNotShownForms =
            ("1 peșteră nearătată ție", "{0} peșteri nearătate ție", "{0} de peșteri nearătate ție"),
        ShapeKinds = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Geometry.TypeNamePoint] = "Punct",
            [Geometry.TypeNameLineString] = "Linie",
            [Geometry.TypeNamePolygon] = "Poligon",
            [Geometry.TypeNameMultiPoint] = "Mai multe puncte",
            [Geometry.TypeNameMultiLineString] = "Mai multe linii",
            [Geometry.TypeNameMultiPolygon] = "Mai multe poligoane",
            [Geometry.TypeNameGeometryCollection] = "Mai multe forme",
        },
    };

    /// <summary>
    /// The wording for a language, by its two-letter name. Anything a write-up has no words in —
    /// including nothing at all — is English.
    /// </summary>
    public static WriteUpWording For(string? language) =>
        string.Equals(language, "ro", StringComparison.OrdinalIgnoreCase) ? Romanian : English;
}
