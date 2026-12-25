// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>How far a survey reaches, as its compile's log measures it, in metres.</summary>
/// <param name="EastWestM">From its westernmost station to its easternmost.</param>
/// <param name="NorthSouthM">From its southernmost station to its northernmost.</param>
/// <param name="VerticalM">From its lowest station to its highest.</param>
public sealed record SurveyExtent(double EastWestM, double NorthSouthM, double VerticalM);

/// <summary>What a compile whose map was too large for its page says of it.</summary>
/// <param name="DrawnAt">The scale it drew at, as 1 to this.</param>
/// <param name="Extent">The survey's extent, when the log measured it.</param>
/// <param name="MaximalScale">The largest scale the log said the map fits at, when it said one.</param>
public sealed record MapTooLarge(int DrawnAt, SurveyExtent? Extent, int? MaximalScale)
{
    /// <summary>Whether the log's own limit rules out every scale a build draws at, so there is none to try.</summary>
    public bool NoScaleFits => TrialScales.RulesOutEveryScale(MaximalScale);
}

/// <summary>A scale to try a map at, and about how large its plan would be there.</summary>
/// <param name="Scale">The scale, as 1 to this.</param>
/// <param name="WidthM">The plan's width on paper at this scale, east to west, in metres; null when the survey's extent is not known.</param>
/// <param name="HeightM">The plan's height on paper, south to north, in metres; null when the extent is not known.</param>
public sealed record ScaleProposal(int Scale, double? WidthM, double? HeightM);

/// <summary>
/// The scales a build whose map was too large for a page at its scale is offered to try instead:
/// the smallest standard scales at which the survey's extent fits a page with room to spare.
/// </summary>
/// <remarks>
/// <para>
/// Therion draws a map as one page, and the page cannot be larger than its typesetting allows:
/// TeX's largest dimension is about 5.76 m and a PDF page's about 5.08 m. A page is counted as
/// fitting when the survey's longest extent, with a tenth added for the map's frame, legend and
/// the stations' symbols beyond the outermost shot, is at most <see cref="PageLimitMetres"/>. The
/// extent comes from the compile's own log, so the reckoning is an estimate: the elevations can
/// be wider than the plan, and a trial that is still too large offers the next scales again.
/// </para>
/// <para>
/// A scale is always smaller than the one the build drew at (a larger number), and never larger
/// than what Therion's log names as the largest the map can be drawn at, when it names one.
/// Pure: the same figures give the same offers.
/// </para>
/// </remarks>
public static class TrialScales
{
    /// <summary>The compile's result member saying a map was too large for a page at the build's scale.</summary>
    public const string MapTooLargeMember = "mapTooLarge";

    /// <summary>The compile's result member giving the scale it drew at.</summary>
    public const string ScaleMember = "scale";

    /// <summary>The compile's result member giving the survey's extent, for a map too large.</summary>
    public const string ExtentMember = "extent";

    /// <summary>The compile's result member giving the largest scale Therion said the map fits at.</summary>
    public const string MaximalScaleMember = "maximalScale";

    /// <summary>The scales offered, as 1 to each, smallest number first.</summary>
    public static readonly IReadOnlyList<int> Standard = [500, 1000, 2000, 2500, 5000, 10000, 20000, 25000, 50000];

    /// <summary>The longest side a page is counted as fitting at, in metres.</summary>
    public const double PageLimitMetres = 5.0;

    /// <summary>What is added to the survey's extent for what the map draws around it.</summary>
    public const double Margin = 1.1;

    /// <summary>How many scales are offered.</summary>
    public const int Offered = 3;

    /// <summary>The longest of a survey's three extents, in metres: the side a page has to hold, plan or elevation.</summary>
    public static double LongestM(SurveyExtent extent)
    {
        ArgumentNullException.ThrowIfNull(extent);
        return Math.Max(extent.EastWestM, Math.Max(extent.NorthSouthM, extent.VerticalM));
    }

    /// <summary>The longest side the map's page would have at <paramref name="scale"/>, in metres, frame included.</summary>
    public static double PageLongestM(SurveyExtent extent, int scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 1);
        return LongestM(extent) * Margin / scale;
    }

    /// <summary>Whether the survey's map fits a page at <paramref name="scale"/>.</summary>
    public static bool Fits(SurveyExtent extent, int scale) => PageLongestM(extent, scale) <= PageLimitMetres;

    /// <summary>
    /// The scales to offer a build whose map was too large at <paramref name="drawnAt"/>: the
    /// <see cref="Offered"/> smallest standard scales above it that fit, each with the plan's size
    /// there. Without the extent, the next standard scales above it. When none of the standard
    /// scales above it fits, the largest of them alone; none when it drew at the largest already —
    /// the free value is there for anything beyond — and none when Therion's own limit rules every
    /// scale out.
    /// </summary>
    /// <param name="drawnAt">The scale the build drew at, as 1 to this.</param>
    /// <param name="extent">The survey's extent, when its log measured it.</param>
    /// <param name="maximalScale">The largest scale Therion's log said the map can be drawn at, when it said one.</param>
    public static IReadOnlyList<ScaleProposal> Propose(int drawnAt, SurveyExtent? extent, int? maximalScale)
    {
        if (RulesOutEveryScale(maximalScale))
        {
            return [];
        }

        var floor = Math.Max(drawnAt + 1, maximalScale ?? 0);
        var above = Standard.Where(s => s >= floor).ToList();
        var chosen = extent is null
            ? above.Take(Offered).ToList()
            : above.Where(s => Fits(extent, s)).Take(Offered).ToList();
        if (chosen.Count == 0 && above.Count > 0)
        {
            chosen = [above[^1]];
        }

        return [.. chosen.Select(s => new ScaleProposal(
            s,
            extent is null ? null : extent.EastWestM / s,
            extent is null ? null : extent.NorthSouthM / s))];
    }

    /// <summary>
    /// Whether <paramref name="maximalScale"/>, the largest scale Therion said the map can be drawn
    /// at, is smaller than any a build draws at: then no scale fits. A part of the survey or of a
    /// drawing lying very far from the rest is what makes it so.
    /// </summary>
    public static bool RulesOutEveryScale(int? maximalScale) => maximalScale > SurveyUploadRunOptions.MaxMapScale;

    /// <summary>The extent as the compile's result holds it: metres, rounded to the decimetre.</summary>
    public static IReadOnlyDictionary<string, double> ExtentData(SurveyExtent extent)
    {
        ArgumentNullException.ThrowIfNull(extent);
        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["eastWest"] = Math.Round(extent.EastWestM, 1),
            ["northSouth"] = Math.Round(extent.NorthSouthM, 1),
            ["vertical"] = Math.Round(extent.VerticalM, 1),
        };
    }

    /// <summary>
    /// What a compile's result data says of a map too large for its page; null when it says the
    /// map was not too large, or says it in no shape read here. Read tolerantly: a member of an
    /// unexpected shape is left out rather than failing the reading.
    /// </summary>
    public static MapTooLarge? Read(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } given
            || !given.TryGetProperty(MapTooLargeMember, out var tooLarge) || tooLarge.ValueKind != JsonValueKind.True
            || !given.TryGetProperty(ScaleMember, out var scale) || scale.ValueKind != JsonValueKind.Number
            || !scale.TryGetInt32(out var drawnAt) || !Allowed(drawnAt))
        {
            return null;
        }

        SurveyExtent? extent = null;
        if (given.TryGetProperty(ExtentMember, out var measured) && measured.ValueKind == JsonValueKind.Object
            && Metres(measured, "eastWest") is { } eastWest && Metres(measured, "northSouth") is { } northSouth)
        {
            extent = new SurveyExtent(eastWest, northSouth, Metres(measured, "vertical") ?? 0);
        }

        int? maximal = given.TryGetProperty(MaximalScaleMember, out var named) && named.ValueKind == JsonValueKind.Number
            && named.TryGetInt32(out var value) && value >= SurveyUploadRunOptions.MinMapScale
            ? value
            : null;
        return new MapTooLarge(drawnAt, extent, maximal);
    }

    private static double? Metres(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var metres) && double.IsFinite(metres) && metres is >= 0 and < 1e7
            ? metres
            : null;

    /// <summary>Whether <paramref name="scale"/> is one a build may be tried at: a scale a build draws at.</summary>
    public static bool Allowed(int scale) =>
        scale is >= SurveyUploadRunOptions.MinMapScale and <= SurveyUploadRunOptions.MaxMapScale;
}
