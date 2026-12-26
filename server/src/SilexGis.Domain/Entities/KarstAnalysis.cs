// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

public enum KarstAnalysisStatus
{
    Queued = 0,
    Running = 1,
    Ready = 2,
    Failed = 3,
}

/// <summary>
/// One analysis of a survey's passage network that somebody asked the karstnet worker for: what was
/// asked, and what came of it.
/// </summary>
/// <remarks>
/// It hangs on the measured network and not on the survey model, so reading the survey again takes
/// every analysis of the old network with it. There is one row for each set of parameters: asking for
/// the same thing again answers with the row that is there. Calling a run off is deleting its row,
/// which the run notices.
/// </remarks>
public class KarstAnalysis
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid SurveyModelId { get; set; }

    public SurveyTopology? Topology { get; set; }

    /// <summary>One of <see cref="Surveys.KarstAnalysisKinds.All"/>.</summary>
    public required string Kind { get; set; }

    /// <summary>A <see cref="Surveys.KarstAnalysisParameters"/> as JSON, every default filled in.</summary>
    public required string Parameters { get; set; }

    public KarstAnalysisStatus Status { get; set; }

    /// <summary>Who asked; null once that account is gone.</summary>
    public Guid? RequestedByUserId { get; set; }

    public long? ProcessingJobId { get; set; }

    /// <summary>A stable code of why there is no result; null otherwise.</summary>
    public string? FailureCode { get; set; }

    /// <summary>A <see cref="Surveys.KarstAnalysisResult"/> as JSON; null until the run is ready.</summary>
    public string? Result { get; set; }

    /// <summary>
    /// A <see cref="Surveys.KarstElements"/> as JSON: the answer leg by leg or station by station, for an
    /// analysis that has one. As large as the survey, and it says where things are, so it is read only
    /// to be drawn.
    /// </summary>
    public string? Elements { get; set; }

    /// <summary>The karstnet release that computed it; null until then.</summary>
    public string? KarstnetVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ComputedAt { get; set; }
}
