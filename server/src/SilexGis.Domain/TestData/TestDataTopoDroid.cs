// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace SilexGis.Domain.TestData;

/// <summary>
/// Writes the archive TopoDroid exports a survey as — a <c>manifest</c> naming the app's version,
/// its database version, the survey and its day, then <c>survey.sql</c> with the survey, its shots
/// and its fixed point as the app's own <c>INSERT</c> statements, then the survey's note — from a
/// generated cave network. Stations are numbered as TopoDroid numbers them, legs and splays are
/// measured from the network's coordinates, and the main entrance is the fixed point.
/// </summary>
public static class TestDataTopoDroid
{
    /// <summary>The TopoDroid version and database version the archive says it was written by.</summary>
    public const string AppVersion = "6.5.34 605034";

    public const int DatabaseVersion = 60;

    public static byte[] Archive(
        CaveNetwork network, string surveyName, string caveTitle, IReadOnlyList<string> team, double entranceLon, double entranceLat, double entranceAltitudeM,
        string note = "Topografie inventată de generatorul de date de test. Nu este o peșteră reală.")
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(team);
        var date = network.Surveys.Count > 0 ? network.Surveys[^1].Date : new DateOnly(2020, 1, 1);
        var day = date.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
        var name = TestDataTherion.Keyword(surveyName);
        var manifest = $"{AppVersion}\n{DatabaseVersion}\n{name}\n{day}\n";

        var sql = new StringBuilder("\n");
        sql.Append(CultureInfo.InvariantCulture, $"INSERT into surveys values( 1, \"{Quote(name)}\", \"{day}\", \"{Quote(string.Join("; ", team))}\", 0.0000, \"{Quote(caveTitle)}\", \"0\", 1, 0, 0, 0 0 );\n");
        sql.Append("INSERT into plots values( 1, 1, \"1p\", 1, 0, \"0\", \"\", 0.00, 0.00, 30.00, 0.00, 0.00, \"\", \"\", 0, 0, -1.00, 0.00, 0.00, 0.00 );\n");
        sql.Append("INSERT into plots values( 1, 2, \"1s\", 2, 0, \"0\", \"\", 0.00, 0.00, 30.00, 0.00, 0.00, \"\", \"\", 0, 0, -1.00, 0.00, 0.00, 0.00 );\n");
        var millis = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero).ToUnixTimeSeconds();
        var id = 0;
        foreach (var leg in network.Legs)
        {
            var (length, compass, clino) = TestDataTherion.Measure(network, leg);
            var to = leg.Splay ? string.Empty : leg.To.ToString(CultureInfo.InvariantCulture);
            var extend = leg.Splay ? 0 : 1;
            sql.Append(CultureInfo.InvariantCulture,
                $"INSERT into shots values( 1, {++id}, \"{leg.From}\", \"{to}\", {length:0.000}, {compass:0.00}, {clino:0.00}, 0.00, 0.00, 0.00, 0.00, {extend}, 0, 0, 0, \"\", 1, {millis + (id * 20)}, 0, 0.00, \"\", 0, 0, 0, 0, 0, 0, 0, 0 );\n");
        }

        var entrance = Math.Max(0, network.Stations.ToList().FindIndex(s => s.Entrance));
        sql.Append(CultureInfo.InvariantCulture,
            $"INSERT into fixeds values( 1, 1, \"{entrance}\", {entranceLon:0.0000000}, {entranceLat:0.0000000}, {entranceAltitudeM + 40:0.00}, {entranceAltitudeM:0.00}, \"intrare\", 0, 2, \"\", 0.0000000, 0.0000000, 0.0, 2, 2, 0.0000, 5.0, -1.0, 1.000000, 1.000000 );\n");

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry(archive, "manifest", manifest);
            Entry(archive, "survey.sql", sql.ToString());
            Entry(archive, name + ".txt", note + "\n");
        }

        return buffer.ToArray();
    }

    private static void Entry(ZipArchive archive, string name, string text)
    {
        // A fixed date, so the same survey is the same bytes on every machine.
        var entry = archive.CreateEntry(name);
        entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    private static string Quote(string text) => text.Replace("\"", "'", StringComparison.Ordinal);
}
