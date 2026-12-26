// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Surveys;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>
/// Reads the part of the worker's answer that speaks of single legs and stations. The worker knows a
/// station by its place in the network it was handed; what is kept is the number the survey file gives
/// it, by which the stored stations are found.
/// </summary>
internal static class KarstElementsReading
{
    private sealed record Gap(int From, int To, double DistanceM);

    private sealed record Answered(
        int[]? Stations, int[]? StationValues, double?[]? WidthsM, double?[]? HeightsM, bool[]? Junction,
        double[][]? WidthRangesM, double[][]? HeightRangesM, int[][]? Legs, double[]? LegValues, int[][]? WallShots, Gap[]? Joints, Gap[]? Loops);

    private sealed record Answer(Answered? Elements);

    /// <summary>The part as it is stored.</summary>
    /// <param name="numbers">For each station handed over, its number in the survey file.</param>
    /// <exception cref="KarstnetException">
    /// The answer has no such part or not all that this analysis answers with, speaks of stations that were
    /// not handed over, or gives figures that cannot be.
    /// </exception>
    public static string Read(string kind, JsonElement data, IReadOnlyList<long> numbers)
    {
        try
        {
            if (data.Deserialize<Answer>(JsonSerializerOptions.Web)?.Elements is { } a && Answers(kind, a))
            {
                KarstLegElement Leg(int[] ends, double? share = null) => new(numbers[ends[0]], numbers[ends[1]], share);
                KarstGap Join(Gap gap) => new(numbers[gap.From], numbers[gap.To], gap.DistanceM);
                return new KarstElements(
                    a.Legs?.Select((leg, i) => Leg(leg, a.LegValues?[i])).ToList(),
                    a.Stations?.Select((station, i) => new KarstStationElement(
                        numbers[station], a.StationValues?[i], a.WidthsM?[i], a.HeightsM?[i], a.Junction?[i], Range(a, i))).ToList(),
                    a.WallShots?.Select(shot => Leg(shot)).ToList(),
                    a.Joints?.Select(Join).ToList(),
                    a.Loops?.Select(Join).ToList()).Serialize();
            }
        }
        catch (Exception e) when (e is JsonException or IndexOutOfRangeException or ArgumentException or NullReferenceException)
        {
            // Said below: a list too short for another, a station nobody handed over or a number without
            // bound, which cannot be written down, is no answer.
        }

        throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer does not fit the network it was given.");
    }

    private static KarstSizeRange? Range(Answered a, int i) =>
        a is { WidthRangesM: { } widths, HeightRangesM: { } heights } ? new(widths[i][0], widths[i][1], heights[i][0], heights[i][1]) : null;

    /// <summary>Whether every size is above nought and lies between the two ends of its range.</summary>
    private static bool Ranged(double?[] sizes, double[][] ranges) =>
        sizes.Length == ranges.Length
        && sizes.Zip(ranges).All(pair => pair.Second is [> 0 and var low, var high] && pair.First >= low && pair.First <= high);

    private static bool Answers(string kind, Answered a) => kind switch
    {
        KarstAnalysisKinds.Flow => a is { Legs: not null, LegValues: not null } && a.LegValues.All(share => share is >= 0 and <= 1),
        KarstAnalysisKinds.Sectors =>
            a is { Legs: not null, Stations: not null, StationValues: not null } && a.StationValues.All(sector => sector >= 0),
        KarstAnalysisKinds.PassageSize =>
            a is { Legs: not null, Stations: not null, WidthsM: not null, HeightsM: not null, Junction: not null }
            && a.WidthsM.Concat(a.HeightsM).All(metres => metres is null or >= 0),
        KarstAnalysisKinds.PassageSizeEstimate =>
            a is { Legs: not null, Stations: not null, WidthsM: not null, HeightsM: not null, WidthRangesM: not null, HeightRangesM: not null }
            && Ranged(a.WidthsM, a.WidthRangesM) && Ranged(a.HeightsM, a.HeightRangesM),
        KarstAnalysisKinds.CleanUp =>
            a is { WallShots: not null, Joints: not null, Loops: not null } && a.Joints.Concat(a.Loops).All(gap => gap.DistanceM >= 0),
        _ => false,
    };
}
