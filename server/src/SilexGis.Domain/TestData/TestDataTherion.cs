// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace SilexGis.Domain.TestData;

/// <summary>
/// Writes a generated cave's survey as Therion source: the <c>.th</c> file a surveyor would keep,
/// with one centreline a survey trip, and a configuration that compiles it.
/// </summary>
/// <remarks>
/// <para>
/// The shots are worked back from the stations' positions — length, compass bearing and clino
/// from one station to the next — so the compiled survey lands where the generated one stands, to
/// the rounding of the written numbers: a millimetre on the length, a hundredth of a degree on
/// the angles.
/// </para>
/// <para>
/// Passage sizes are written per station in a <c>data dimensions</c> block after the shots, so
/// each station's left, right, up and down is stated once rather than repeated on every shot that
/// starts there. Wall shots go to an anonymous station (<c>-</c>) under <c>flags splay</c>.
/// Entrances are marked with Therion's <c>entrance</c> station flag, in the centreline that first
/// names the station.
/// </para>
/// </remarks>
public static class TestDataTherion
{
    /// <summary>
    /// The survey as a <c>.th</c> file: a survey named <paramref name="surveyName"/> (made a valid
    /// Therion name, see <see cref="Keyword"/>), titled <paramref name="caveTitle"/>, with a
    /// centreline for each of the network's surveys, dated and with <paramref name="team"/> as its
    /// team.
    /// </summary>
    public static string Th(CaveNetwork network, string surveyName, string caveTitle, IReadOnlyList<string> team)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(surveyName);
        ArgumentNullException.ThrowIfNull(caveTitle);
        ArgumentNullException.ThrowIfNull(team);

        var names = network.Stations.Select(s => s.Name.Length == 0 ? string.Empty : Keyword(s.Name)).ToList();
        var text = new StringBuilder();
        text.Append("encoding utf-8\n");
        text.Append("# Invented survey data, written by the SilexGIS test-data generator.\n\n");
        text.Append("survey ").Append(Keyword(surveyName)).Append(" -title ").Append(Quoted(caveTitle)).Append("\n\n");

        var flagged = new HashSet<int>();
        for (var s = 0; s < network.Surveys.Count; s++)
        {
            var legs = network.Legs.Where(l => l.Survey == s).ToList();
            if (legs.Count == 0)
            {
                continue;
            }

            text.Append("  centreline\n");
            text.Append("    date ").Append(network.Surveys[s].Date.ToString("yyyy'.'MM'.'dd", CultureInfo.InvariantCulture)).Append('\n');
            foreach (var person in team.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                text.Append("    team ").Append(Quoted(person)).Append('\n');
            }

            text.Append("    units length meters\n");
            text.Append("    units compass clino degrees\n");
            text.Append("    data normal from to length compass clino\n");
            foreach (var leg in legs.Where(l => !l.Splay))
            {
                Shot(text, network, leg, names[leg.From], names[leg.To]);
            }

            var splays = legs.Where(l => l.Splay).ToList();
            if (splays.Count > 0)
            {
                text.Append("    flags splay\n");
                foreach (var leg in splays)
                {
                    Shot(text, network, leg, names[leg.From], "-");
                }

                text.Append("    flags not splay\n");
            }

            // Each station's size once, in the centreline of the first survey that reached it.
            var stations = legs.SelectMany(l => l.Splay ? [l.From] : new[] { l.From, l.To })
                .Where(i => names[i].Length > 0 && flagged.Add(i))
                .ToList();
            text.Append("    data dimensions station left right up down\n");
            foreach (var i in stations)
            {
                var st = network.Stations[i];
                text.Append("    ").Append(names[i])
                    .Append(' ').Append(Metres(st.Left))
                    .Append(' ').Append(Metres(st.Right))
                    .Append(' ').Append(Metres(st.Up))
                    .Append(' ').Append(Metres(st.Down))
                    .Append('\n');
            }

            foreach (var i in stations.Where(i => network.Stations[i].Entrance))
            {
                text.Append("    station ").Append(names[i]).Append(" \"entrance\" entrance\n");
            }

            text.Append("  endcentreline\n\n");
        }

        text.Append("endsurvey\n");
        return text.ToString();
    }

    /// <summary>
    /// A <c>thconfig</c> that compiles <paramref name="thFileName"/> into a 3D model
    /// (<c>cave.lox</c>) and a plan (<c>plan.pdf</c>).
    /// </summary>
    public static string Thconfig(string thFileName, string surveyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thFileName);
        ArgumentNullException.ThrowIfNull(surveyName);
        return "encoding utf-8\n"
            + "# Compiles the invented survey written by the SilexGIS test-data generator.\n\n"
            + "source " + thFileName + "\n\n"
            + "select " + Keyword(surveyName) + "\n\n"
            + "export model -o cave.lox\n"
            + "export map -o plan.pdf\n";
    }

    /// <summary>
    /// A name Therion takes for a survey or a station: letters, digits, <c>_</c> and <c>-</c>,
    /// diacritics dropped, anything else an underscore, and never starting with a hyphen or
    /// empty.
    /// </summary>
    public static string Keyword(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder(name.Length);
        foreach (var ch in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            text.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        }

        if (text.Length == 0 || text[0] == '-')
        {
            text.Insert(0, '_');
        }

        return text.ToString();
    }

    /// <summary>Length, bearing and clino of a leg, from its stations' positions.</summary>
    public static (double LengthM, double CompassDeg, double ClinoDeg) Measure(CaveNetwork network, CaveNetworkLeg leg)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(leg);
        var a = network.Stations[leg.From];
        var b = network.Stations[leg.To];
        var (dx, dy, dz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var plan = Math.Sqrt((dx * dx) + (dy * dy));
        var compass = plan < 1e-9 ? 0 : (Math.Atan2(dx, dy) * 180 / Math.PI + 360) % 360;
        var clino = Math.Atan2(dz, plan) * 180 / Math.PI;
        return (Math.Sqrt((plan * plan) + (dz * dz)), compass, clino);
    }

    private static void Shot(StringBuilder text, CaveNetwork network, CaveNetworkLeg leg, string from, string to)
    {
        var (length, compass, clino) = Measure(network, leg);
        var bearing = Math.Round(compass, 2);
        text.Append("    ").Append(from).Append(' ').Append(to)
            .Append(' ').Append(length.ToString("0.000", CultureInfo.InvariantCulture))
            .Append(' ').Append((bearing >= 360 ? 0 : bearing).ToString("0.00", CultureInfo.InvariantCulture))
            .Append(' ').Append(clino.ToString("0.00", CultureInfo.InvariantCulture))
            .Append('\n');
    }

    private static string Metres(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>A Therion string: double quotes, with any inside it turned to single ones and line breaks to spaces.</summary>
    private static string Quoted(string value) =>
        "\"" + value.Replace('"', '\'').Replace('\n', ' ').Replace('\r', ' ') + "\"";
}
