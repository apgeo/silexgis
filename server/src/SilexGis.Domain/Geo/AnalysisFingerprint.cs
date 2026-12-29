// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SilexGis.Domain.Geo;

/// <summary>The kinds of result that are kept.</summary>
public static class AnalysisResultKinds
{
    /// <summary>The shortest line between two caves' line work.</summary>
    public const string ClosestApproach = "closest_approach";
}

/// <summary>
/// The mark of everything an analysis was computed from. Two computations with the same mark give the
/// same answer; whatever could change the answer has to be one of the parts, the method's own revision
/// included.
/// </summary>
public static class AnalysisFingerprint
{
    /// <summary>The mark of these parts, in this order: 64 hexadecimal digits.</summary>
    public static string Of(params IReadOnlyList<string> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        // Each part is written behind its length, so that no two lists of parts read as one text.
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
