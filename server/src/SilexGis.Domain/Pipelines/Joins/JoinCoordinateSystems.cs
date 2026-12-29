// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>
/// The names of the coordinate systems Therion reads, as its book lists them, for a name somebody
/// typed that is going to be written into a file. A closed list of forms: a name of any other form is
/// refused, so that nothing but a name can come through it.
/// </summary>
public static partial class JoinCoordinateSystems
{
    private static readonly HashSet<string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        "lat-long", "long-lat", "ETRS", "EUR79z30", "JTSK", "iJTSK", "JTSK03", "iJTSK03", "S-MERC",
    };

    public static bool IsKnown(string? name)
    {
        if (name is not { Length: > 0 and <= 20 })
        {
            return false;
        }

        if (Named.Contains(name) || Coded().IsMatch(name) || Square().IsMatch(name))
        {
            return true;
        }

        var zone = Zone().Match(name);
        if (!zone.Success)
        {
            return false;
        }

        var number = int.Parse(zone.Groups["zone"].Value, CultureInfo.InvariantCulture);
        return zone.Groups["grid"].Value.Equals("UTM", StringComparison.OrdinalIgnoreCase)
            ? number is >= 1 and <= 60
            : number is >= 28 and <= 37 && !zone.Groups["half"].Success;
    }

    [GeneratedRegex(@"^(EPSG|ESRI):[1-9][0-9]{0,5}\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Coded();

    [GeneratedRegex(@"^OSGB:[HNOST][A-HJ-Z]\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Square();

    [GeneratedRegex(@"^(?<grid>UTM|ETRS)(?<zone>[1-9][0-9]?)(?<half>[NS])?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Zone();
}
