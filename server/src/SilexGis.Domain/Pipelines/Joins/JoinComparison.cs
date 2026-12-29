// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>What one compiled survey measures, as far as its model and its compiler's log say; a figure nothing gives is null.</summary>
/// <param name="LengthM">The length of its passages, in metres.</param>
/// <param name="DepthM">The height between its lowest and its highest station, in metres.</param>
/// <param name="Loops">How many loops its shots close.</param>
/// <param name="AverageLoopErrorPercent">The average error of those loops, in percent of their length.</param>
/// <param name="Pieces">In how many pieces nothing joins it is.</param>
public sealed record JoinFigures(double? LengthM, double? DepthM, int? Loops, double? AverageLoopErrorPercent, int? Pieces);

/// <summary>One loop as the compiler's log lists it.</summary>
/// <param name="ErrorPercent">Its error in percent of its length.</param>
/// <param name="ErrorM">Its error in metres.</param>
/// <param name="LengthM">Its length in metres.</param>
/// <param name="Stations">The stations it passes through, as the log names them.</param>
public sealed record JoinLoop(double ErrorPercent, double ErrorM, double LengthM, string Stations);

/// <summary>A sentence the figures give reason for: its code, and the numbers it is said with.</summary>
public sealed record JoinRemark(string Code, double? Value = null, double? Other = null);

/// <summary>All that one compile tells of itself for a comparison.</summary>
/// <param name="Figures">Its figures.</param>
/// <param name="Loops">Every loop its log lists.</param>
/// <param name="NoFixedPoint">Whether the compiler had no fixed point and made one up; null when no log says.</param>
/// <param name="ShotsM">
/// The length of its shots as they were measured, in metres: a model's length is taken after the
/// errors of the loops were spread over the shots, which can shorten it by any amount. Null when no log says.
/// </param>
public sealed record JoinMeasured(JoinFigures Figures, IReadOnlyList<JoinLoop> Loops, bool? NoFixedPoint, double? ShotsM = null);

/// <summary>The project before the join, the new survey alone and the two joined, side by side.</summary>
/// <param name="Project">The project, from the ordinary build of the same commit; null when there is none.</param>
/// <param name="NewSurvey">The new survey, from its own compile; null when it was not compiled.</param>
/// <param name="Joined">The two joined, from the trial build; null until it ended well.</param>
/// <param name="LoopsBefore">The project's five worst loops.</param>
/// <param name="LoopsAfter">The joined project's five worst loops.</param>
/// <param name="NewLoops">How many loops the join itself made; null when a figure it needs is missing.</param>
/// <param name="Remarks">What the figures say, the most important first.</param>
public sealed record JoinComparison(
    JoinFigures? Project,
    JoinFigures? NewSurvey,
    JoinFigures? Joined,
    IReadOnlyList<JoinLoop> LoopsBefore,
    IReadOnlyList<JoinLoop> LoopsAfter,
    int? NewLoops,
    IReadOnlyList<JoinRemark> Remarks);

/// <summary>The codes of the sentences drawn from a comparison; the client words each in the reader's language.</summary>
public static class JoinRemarks
{
    /// <summary>One tie closes no loop, so no figure tells whether the station is the right one.</summary>
    public const string OneTie = "join.one_tie";

    /// <summary>
    /// Several ties, and the project has no more loops with the join than without: either they do not
    /// close one, or one was lost. No figure tells whether the stations are the right ones.
    /// </summary>
    public const string NoNewLoops = "join.no_new_loops";

    /// <summary>
    /// Several ties, and how many loops they closed is not known, for want of a build of the project or
    /// of a log that says: whether the stations are the right ones was not looked at.
    /// </summary>
    public const string LoopsUnknown = "join.loops_unknown";

    /// <summary>The join closed loops of its own; the value is how many.</summary>
    public const string NewLoops = "join.new_loops";

    /// <summary>A loop the join closed has a large error; the value is that error in percent.</summary>
    public const string LoopErrorHigh = "join.loop_error_high";

    /// <summary>The joined project is in more pieces than the project was; the value is how many now, the other how many before.</summary>
    public const string MorePieces = "join.more_pieces";

    /// <summary>The joined project is shorter than its two parts; the value is by how many metres.</summary>
    public const string PartMissing = "join.part_missing";

    /// <summary>The project's configuration does not select the new survey, so the model does not hold it.</summary>
    public const string NotSelected = "join.not_selected";

    /// <summary>The joined model has no fixed point: depths are right, heights above the sea are not.</summary>
    public const string NoFixedPoint = "join.no_fixed_point";

    public static IReadOnlyList<string> All { get; } =
        [OneTie, NoNewLoops, LoopsUnknown, NewLoops, LoopErrorHigh, MorePieces, PartMissing, NotSelected, NoFixedPoint];
}

/// <summary>Puts the three compiles of a join side by side and draws the sentences from them.</summary>
public static class JoinComparisons
{
    /// <summary>How many loops of each side are shown.</summary>
    public const int WorstLoops = 5;

    /// <summary>From which error on, in percent, a loop the join closed is pointed out.</summary>
    public const double HighLoopErrorPercent = 5;

    /// <summary>How many times the project's average error a loop the join closed may have before it is pointed out.</summary>
    public const double HighLoopErrorTimesAverage = 3;

    /// <summary>By what part the joined length may stay below the sum of its two before it is pointed out.</summary>
    public const double MissingLengthShare = 0.01;

    /// <summary>How near two lengths written to the centimetre have to be to be the same.</summary>
    private const double SameLengthM = 0.011;

    /// <param name="project">The project's ordinary build of the same commit; null when there is none.</param>
    /// <param name="survey">The new survey's own compile; null when there is none.</param>
    /// <param name="joined">The trial build; null until it ended well.</param>
    /// <param name="links">How many links the request asks for: every point tied to another, and every fixed one.</param>
    /// <param name="selected">Whether the joined model holds the new survey; null when that cannot be told.</param>
    public static JoinComparison Of(JoinMeasured? project, JoinMeasured? survey, JoinMeasured? joined, int links, bool? selected)
    {
        int? newLoops = project?.Figures.Loops is { } before && survey?.Figures.Loops is { } own && joined?.Figures.Loops is { } after
            ? after - before - own
            : null;
        return new JoinComparison(
            project?.Figures,
            survey?.Figures,
            joined?.Figures,
            Worst(project),
            Worst(joined),
            newLoops,
            joined is null ? [] : [.. Remarks(project, survey, joined, newLoops, links, selected)]);
    }

    private static List<JoinLoop> Worst(JoinMeasured? measured) =>
        [.. (measured?.Loops ?? []).OrderByDescending(l => l.ErrorPercent).ThenByDescending(l => l.ErrorM).Take(WorstLoops)];

    private static IEnumerable<JoinRemark> Remarks(
        JoinMeasured? project, JoinMeasured? survey, JoinMeasured joined, int? newLoops, int links, bool? selected)
    {
        if (selected == false)
        {
            yield return new JoinRemark(JoinRemarks.NotSelected);
        }

        if (joined.Figures.Pieces is { } pieces && project?.Figures.Pieces is { } piecesBefore && pieces > piecesBefore)
        {
            yield return new JoinRemark(JoinRemarks.MorePieces, pieces, piecesBefore);
        }

        if (newLoops > 0 && ErrorOfNew(project!, survey!, joined) is { } worst
            && (worst > HighLoopErrorPercent
                || (project!.Figures.AverageLoopErrorPercent is > 0 and var average && worst > HighLoopErrorTimesAverage * average)))
        {
            yield return new JoinRemark(JoinRemarks.LoopErrorHigh, worst, project!.Figures.AverageLoopErrorPercent);
        }

        // A wrong station shows in no figure when nothing closes a loop over it.
        if (!(newLoops > 0))
        {
            yield return new JoinRemark(links <= 1 ? JoinRemarks.OneTie : newLoops is null ? JoinRemarks.LoopsUnknown : JoinRemarks.NoNewLoops);
        }

        // Where the survey is not in the model at all, that is said and its length is missing for that reason.
        var measured = project?.ShotsM is not null && survey?.ShotsM is not null && joined.ShotsM is not null;
        double? Length(JoinMeasured? of) => measured ? of?.ShotsM : of?.Figures.LengthM;
        if (selected != false
            && Length(project) is { } lengthBefore && Length(survey) is { } ownLength && Length(joined) is { } length
            && length < (lengthBefore + ownLength) * (1 - MissingLengthShare))
        {
            yield return new JoinRemark(JoinRemarks.PartMissing, Math.Round(lengthBefore + ownLength - length, 2));
        }

        if (newLoops > 0)
        {
            yield return new JoinRemark(JoinRemarks.NewLoops, newLoops);
        }

        if (joined.NoFixedPoint == true)
        {
            yield return new JoinRemark(JoinRemarks.NoFixedPoint);
        }
    }

    /// <summary>
    /// The error of the worst loop the join closed, in percent. The compiler lists its loops last, so
    /// the log of one that stopped at a map has none; the average of all loops stands in for it then.
    /// </summary>
    private static double? ErrorOfNew(JoinMeasured project, JoinMeasured survey, JoinMeasured joined) =>
        joined.Loops.Count == 0 ? joined.Figures.AverageLoopErrorPercent : WorstNew(project, survey, joined)?.ErrorPercent;

    /// <summary>
    /// The worst of the loops neither side had alone. The project keeps its stations' names, so its
    /// loops are known by them; the new survey's names are longer once it is joined, so its loops are
    /// known by their length and error.
    /// </summary>
    private static JoinLoop? WorstNew(JoinMeasured project, JoinMeasured survey, JoinMeasured joined)
    {
        var known = project.Loops.Select(l => l.Stations).ToHashSet(StringComparer.Ordinal);
        return joined.Loops
            .Where(l => !known.Contains(l.Stations)
                && !survey.Loops.Any(o => Math.Abs(o.LengthM - l.LengthM) < SameLengthM && Math.Abs(o.ErrorM - l.ErrorM) < SameLengthM))
            .MaxBy(l => l.ErrorPercent);
    }
}
