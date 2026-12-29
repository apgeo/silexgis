// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;

namespace SilexGis.Api.Features.Caves;

/// <summary>Asks how far apart a scan and a survey of the same cave are.</summary>
/// <param name="LineModelId">The line plot to compare the scan with; the cave's current one when null.</param>
public sealed record SurveyModelComparisonRequest(Guid? LineModelId = null);

public sealed class SurveyModelComparisonRequestValidator : AbstractValidator<SurveyModelComparisonRequest>
{
    public SurveyModelComparisonRequestValidator() =>
        RuleFor(x => x.LineModelId).NotEqual(Guid.Empty).When(x => x.LineModelId is not null);
}

/// <summary>What has changed since the figures of a comparison were made.</summary>
public enum SurveyModelComparisonAge
{
    /// <summary>Nothing: they are of the scan and the survey as they are.</summary>
    Current,

    /// <summary>The scan's cloud has been made again.</summary>
    ScanReplaced,

    /// <summary>The scan has been moved.</summary>
    ScanMoved,

    /// <summary>The survey has been replaced or moved.</summary>
    LineChanged,
}

/// <summary>A leg named by its stations.</summary>
public sealed record SurveyModelComparisonLegDto(string From, string To);

/// <summary>A station the scan was placed on, so near by construction.</summary>
/// <param name="DistanceM">How far it is from the nearest rock of the scan, or null when none is within reach.</param>
/// <param name="ResidualM">How far the placing left it from the point it was paired with.</param>
public sealed record SurveyModelComparisonFittedDto(string Name, double? DistanceM, double ResidualM);

/// <summary>What a comparison found. Every distance is to the nearest rock of the scan, so the true gap can be larger.</summary>
/// <param name="CellM">The size of the cells the scan was reduced to: no distance is finer than about this.</param>
/// <param name="ReachM">Stations with no rock of the scan within this distance are taken as not scanned.</param>
/// <param name="Stations">The stations compared, without those the scan was placed on.</param>
/// <param name="Covered">How many of them the scan has rock near. The others are in no other figure.</param>
/// <param name="HalfM">Half of the covered stations are at most this far from rock; null when fewer than five are covered, of which a share says nothing.</param>
/// <param name="NineOfTenM">Nine of ten of them are at most this far; null as above.</param>
/// <param name="WorstM">The furthest of them.</param>
/// <param name="WorstStation">Its name.</param>
/// <param name="Legs">The legs looked at: those with rock of the scan somewhere beside them. Nothing is known of the others.</param>
/// <param name="LegsThrough">How many of them go through rock of the scan; null when the scan is compared too coarsely (cells over 20 cm) to tell, and no leg was looked at.</param>
/// <param name="Through">Those legs, or the first of them.</param>
/// <param name="Fitted">The stations the scan was placed on, when it was placed on this survey.</param>
/// <param name="HeightShiftM">How much higher than the survey the scan lies, when nearly every station is off by nearly the same height. A hint, not a finding.</param>
public sealed record SurveyModelComparisonFiguresDto(
    double CellM,
    double ReachM,
    int Stations,
    int Covered,
    double? HalfM,
    double? NineOfTenM,
    double? WorstM,
    string? WorstStation,
    int Legs,
    int? LegsThrough,
    IReadOnlyList<SurveyModelComparisonLegDto> Through,
    IReadOnlyList<SurveyModelComparisonFittedDto> Fitted,
    double? HeightShiftM)
{
    internal static SurveyModelComparisonFiguresDto Of(ScanComparisonFigures figures) => new(
        figures.CellM,
        ScanComparison.ReachM,
        figures.Stations,
        figures.Covered,
        figures.HalfM,
        figures.NineOfTenM,
        figures.WorstM,
        figures.WorstStation,
        figures.Legs,
        figures.LegsThrough,
        [.. figures.Through.Select(l => new SurveyModelComparisonLegDto(l.From, l.To))],
        [.. figures.Fitted.Select(f => new SurveyModelComparisonFittedDto(f.Name, f.DistanceM, f.ResidualM))],
        figures.HeightShiftM);
}

/// <summary>A comparison of a scan with a line plot of the same cave.</summary>
/// <param name="LineName">What the line plot is called.</param>
/// <param name="Status">Where it has got to. While it is made again, or has failed, the figures made before are still here.</param>
/// <param name="ErrorCode">Why it was refused or failed.</param>
/// <param name="Figures">What it found; null until there is something.</param>
/// <param name="Age">Whether the figures are still of the scan and the survey as they are.</param>
/// <param name="RequestedAt">When it was last asked for.</param>
/// <param name="FinishedAt">When the figures were made, or the refusal.</param>
public sealed record SurveyModelComparisonDto(
    Guid Id,
    Guid ScanModelId,
    Guid LineModelId,
    string LineName,
    ScanComparisonStatus Status,
    string? ErrorCode,
    SurveyModelComparisonFiguresDto? Figures,
    SurveyModelComparisonAge Age,
    DateTimeOffset RequestedAt,
    DateTimeOffset? FinishedAt);

/// <summary>How far one station is from the nearest rock of the scan.</summary>
public sealed record SurveyModelComparisonStationDto(string Name, double DistanceM);

/// <summary>A comparison with its stations.</summary>
/// <param name="Stations">
/// The stations the scan has rock near, the furthest from it first; those the scan was placed on are
/// among them. A station that is not here is not covered by the scan, or is among the nearest of more
/// than are kept.
/// </param>
public sealed record SurveyModelComparisonDetailDto(
    SurveyModelComparisonDto Comparison, IReadOnlyList<SurveyModelComparisonStationDto> Stations);
