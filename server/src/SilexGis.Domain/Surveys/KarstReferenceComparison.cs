// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Surveys;

/// <summary>
/// Compares a survey's stored network figures with the reference implementation's.
/// </summary>
/// <remarks>
/// <para>
/// Counts have to be equal and everything else equal to nine significant places: both sides do the
/// same arithmetic over the same doubles, and what separates them is the order the terms are added
/// in. Anything beyond that is a different reading of the method.
/// </para>
/// <para>
/// A figure undefined on both sides is the same answer. One is undefined here on purpose where the
/// reference gives a number: the two ratios whose denominators are nought or negative for a network
/// of fewer than three nodes, for which the reference happens to print a nought that means nothing.
/// Those are not compared there, or every single-passage survey would be reported. The spread of
/// bearings of a survey of nothing but plumb legs is the same case.
/// </para>
/// <para>
/// The two spreads of direction count each leg into a bin, and the last digit of a bearing decides
/// the bin when the leg lies on the line between two. The two sides compute a bearing by different
/// steps, so such a leg may fall on either side of the line with neither being wrong, and then the
/// spreads say nothing about whether the method was read alike.
/// </para>
/// </remarks>
public static class KarstReferenceComparison
{
    public const double Tolerance = 1e-9;

    /// <summary>The compared figures: the reference's name of each, and this application's value of it.</summary>
    public static IReadOnlyList<(string Figure, Func<SurveyTopology, double?> Ours)> Figures { get; } =
    [
        ("completeGraph.nodeCount", t => t.NodeCount),
        ("completeGraph.edgeCount", t => t.EdgeCount),
        ("completeGraph.componentCount", t => t.ComponentCount),
        ("reducedGraph.nodeCount", t => t.ReducedNodeCount),
        ("reducedGraph.edgeCount", t => t.ReducedEdgeCount),
        ("reducedGraph.componentCount", t => t.ReducedComponentCount),
        ("reducedGraph.cyclomaticNumber", t => t.CyclomaticNumber),
        ("reducedGraph.extremityCount", t => t.ExtremityCount),
        ("reducedGraph.junctionCount", t => t.JunctionCount),
        ("howard.alpha", t => t.Alpha),
        ("howard.beta", t => t.Beta),
        ("howard.gamma", t => t.Gamma),
        ("degree.mean", t => t.MeanDegree),
        ("degree.standardDeviation", t => t.DegreeStandardDeviation),
        ("degree.coefficientOfVariation", t => t.DegreeCoefficientOfVariation),
        ("branches.count", t => t.BranchCount),
        ("branches.loopingCount", t => t.LoopingBranchCount),
        ("branches.minLengthM", t => t.MinBranchLengthM),
        ("branches.maxLengthM", t => t.MaxBranchLengthM),
        ("metrics.meanLengthM", t => t.MeanBranchLengthM),
        ("metrics.lengthCoefficientOfVariation", t => t.BranchLengthCoefficientOfVariation),
        ("metrics.lengthEntropy", t => t.LengthEntropy),
        ("metrics.orientationEntropy", t => t.OrientationEntropy),
        ("metrics.orientation3dEntropy", t => t.OrientationEntropy3D),
        ("metrics.meanTortuosity", t => t.MeanTortuosity),
        ("metrics.averageShortestPathLength", t => t.AverageShortestPathLength),
        ("metrics.centralPointDominance", t => t.CentralPointDominance),
        ("metrics.correlationOfVertexDegree", t => t.CorrelationOfVertexDegree),
        ("graphLibraryOnly.averageClusteringCoefficient", t => t.AverageClusteringCoefficient),
    ];

    /// <summary>The figures that differ, in the order of <see cref="Figures"/>.</summary>
    /// <param name="reference">
    /// The reference's value of every figure, null where it is undefined. A figure missing altogether is
    /// a malformed answer and throws: treated as undefined it could pass for agreement.
    /// </param>
    /// <param name="directionOnBinEdge">Whether a leg points along the line between two bins, which leaves the two spreads of direction undecided.</param>
    public static IReadOnlyList<KarstFigureDifference> Differences(
        SurveyTopology ours, IReadOnlyDictionary<string, double?> reference, bool directionOnBinEdge = false)
    {
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(reference);

        var found = new List<KarstFigureDifference>();
        foreach (var (figure, value) in Figures)
        {
            if (!reference.TryGetValue(figure, out var theirs))
            {
                throw new ArgumentException($"The reference gave no {figure}.", nameof(reference));
            }

            if (figure is "howard.alpha" or "howard.gamma" && ours.ReducedNodeCount <= 2)
            {
                continue;
            }

            if (directionOnBinEdge && figure is ("metrics.orientationEntropy" or "metrics.orientation3dEntropy"))
            {
                continue;
            }

            var mine = value(ours);
            if (figure is "metrics.orientationEntropy" && mine is null && theirs is 0)
            {
                continue;
            }

            if (!Same(mine, theirs))
            {
                found.Add(new KarstFigureDifference(figure, mine, theirs));
            }
        }

        return found;
    }

    private static bool Same(double? a, double? b) =>
        a is { } x && b is { } y
            ? Math.Abs(x - y) <= Tolerance * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)))
            : a is null && b is null;
}
