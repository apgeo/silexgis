// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>How the check of a survey's network figures ended.</summary>
public enum KarstReferenceOutcome
{
    /// <summary>Every figure is the same.</summary>
    Agrees = 0,

    /// <summary>At least one figure is not; <see cref="SurveyTopologyReference.Differences"/> names them.</summary>
    Differs = 1,

    /// <summary>The worker could not measure this network; <see cref="SurveyTopologyReference.FailureCode"/> says why.</summary>
    Failed = 2,
}

/// <summary>One figure the two implementations do not give alike. Null is "undefined for this network".</summary>
public sealed record KarstFigureDifference(string Figure, double? Ours, double? Reference);

/// <summary>
/// What karstnet, the published reference implementation, made of the same passage network a
/// <see cref="SurveyTopology"/> was measured over.
/// </summary>
/// <remarks>
/// It hangs on the measured row and not on the survey model, so that reading the survey again, which
/// replaces that row, takes the check of the old figures with it. The figures the application shows
/// stay its own whatever this says: a difference is a defect to be found, not a second answer.
/// </remarks>
public class SurveyTopologyReference
{
    public Guid SurveyModelId { get; set; }

    public SurveyTopology? Topology { get; set; }

    public KarstReferenceOutcome Outcome { get; set; }

    /// <summary>The karstnet release that measured it.</summary>
    public required string KarstnetVersion { get; set; }

    /// <summary>
    /// The figures that differ, a JSON array of <see cref="KarstFigureDifference"/>; empty unless the
    /// outcome is <see cref="KarstReferenceOutcome.Differs"/>.
    /// </summary>
    public string Differences { get; set; } = "[]";

    /// <summary>A stable code of why the network could not be measured; null otherwise.</summary>
    public string? FailureCode { get; set; }

    public DateTime CheckedAt { get; set; }
}
