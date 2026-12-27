// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// The import of a compiled survey version, shared by an upload's own run and a repository build:
/// what the compiler produced stored as the version's outputs, and the note the version ends with.
/// </summary>
public sealed class SurveyUploadImport(SurveyUploadArtefactStore artefacts)
{
    /// <summary>What a compile left for storing, each output under its catalogue name.</summary>
    /// <param name="project">The project the compiler ran in, or one laid out as it left it.</param>
    /// <param name="expected">What the configuration asked the compiler to write.</param>
    /// <param name="produced">The expected paths the compiler wrote in full.</param>
    /// <param name="log">The compiler's log, read; null when it wrote none that reads as one.</param>
    /// <param name="logText">The compiler's log as text.</param>
    /// <param name="scale">The scale its maps were drawn at, as 1 to this.</param>
    public static SurveyCompiledProject Compiled(
        string project, IReadOnlyList<SurveyExpectedOutput> expected, IReadOnlyCollection<string> produced, TherionLogSummary? log, string logText, int scale)
    {
        var extent = ExtentOf(log);
        var made = produced.ToHashSet(StringComparer.Ordinal);
        var epsg = TherionCoordinateSystems.EpsgOf(log?.OutputCoordinateSystem);
        return new SurveyCompiledProject(
            project,
            [.. expected.Where(e => made.Contains(e.RelativePath)).Select(e => new SurveyProducedOutput(e.Name, e.RelativePath))],
            [.. expected.Where(e => !made.Contains(e.RelativePath)).Select(e => new SurveyProducedOutput(e.Name, e.RelativePath))],
            string.IsNullOrEmpty(logText) ? null : logText,
            epsg,
            // A log that names an output coordinate system is a survey with a position; when no
            // EPSG code is known for it, that is a different fact from a survey fixed nowhere.
            CoordinateSystemUnknown: epsg is null && !string.IsNullOrWhiteSpace(log?.OutputCoordinateSystem),
            MissingPdfCode: SurveyCompileOutcome.MapTooLarge(logText, extent is null ? null : TrialScales.PageLongestM(extent, scale))
                ? SurveyPipelineFailures.MapTooLarge
                : null);
    }

    /// <summary>How far the survey reaches, as the compiler's log measures it; null when it does not.</summary>
    public static SurveyExtent? ExtentOf(TherionLogSummary? log) =>
        log is { EastWestRange: { } eastWest, NorthSouthRange: { } northSouth }
            ? new SurveyExtent(eastWest.Length, northSouth.Length, log.VerticalRange?.Length ?? 0)
            : null;

    /// <summary>
    /// Stores what a compile produced as the version's outputs and answers the note the version
    /// ends with: how many of the outputs asked for were stored, and what stopped its model being read.
    /// </summary>
    /// <param name="asked">How many outputs were asked for.</param>
    /// <param name="sketchesDrawn">Whether the survey's drawings were drawn from sketches.</param>
    /// <param name="linksSkipped">How many links a repository's snapshot held, none of which was unpacked.</param>
    public async Task<string> StoreAsync(
        SurveyUpload upload, Feature cave, SurveyCompiledProject compiled, int asked, bool sketchesDrawn, int linksSkipped, CancellationToken ct)
    {
        var stored = await artefacts.StoreAsync(upload, cave, compiled, ct);
        return SurveyPipelineNotes.Compiled(stored.OutputsStored, asked, sketchesDrawn)
            + (linksSkipped > 0 ? SurveyPipelineNotes.LinksSkipped(linksSkipped) : "")
            + (stored.LinePlotUnplaced ? SurveyPipelineNotes.ModelUnplaced : "")
            + (stored.LinePlotCrsUnknown ? SurveyPipelineNotes.ModelCrsUnknown : "");
    }
}
