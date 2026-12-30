// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A scan as a caller who sees it is told of it.</summary>
/// <param name="CaveFeatureId">The cave it is of.</param>
/// <param name="CaveName">What that cave is called.</param>
/// <param name="CaveSurveyId">The scan's id, as a pipeline file names it.</param>
/// <param name="ScanModelId">Its newest version.</param>
/// <param name="Title">What it is called on the cave's page.</param>
/// <param name="ScannedAt">When it was measured, where that was said.</param>
/// <param name="AddedAt">When its newest version came to the cave.</param>
public sealed record PipelineScanSourceDto(
    Guid CaveFeatureId, string CaveName, Guid CaveSurveyId, Guid ScanModelId, string Title, DateOnly? ScannedAt, DateTimeOffset AddedAt);

/// <summary>A scan a linked repository's surveys are measured against.</summary>
/// <param name="Id">The row's id, to remove it by.</param>
/// <param name="Name">
/// The name it was given; null when a person gave it to a scan the caller does not see, unless the
/// caller may change the repository's settings: what was typed may tell what the scan is of.
/// </param>
/// <param name="TargetId">The target whose survey is measured.</param>
/// <param name="WarnOver">In metres: nine of ten stations further from scanned rock than this is a warning; null for none.</param>
/// <param name="FromFile">The pipeline file names it; it is changed there and not here.</param>
/// <param name="Scan">
/// The scan; null when there is none of this id among the project's caves that the caller sees — one
/// answer for a deleted scan, another cave's, one that never was and one that is not the caller's.
/// </param>
public sealed record PipelineScanDto(Guid Id, string? Name, string TargetId, double? WarnOver, bool FromFile, PipelineScanSourceDto? Scan);

/// <summary>The scans a linked repository names, and for who may change its settings, those that can be added.</summary>
/// <param name="Named">Those named, the pipeline file's first.</param>
/// <param name="MayEdit">The caller may add and remove them.</param>
/// <param name="Available">For a caller who may: every finished scan of the project's caves the caller sees.</param>
/// <param name="Targets">For a caller who may: the targets a scan can be of.</param>
/// <param name="MostWarnOver">The greatest distance a warning can be asked for over, in metres: rock further from a station does not count.</param>
public sealed record PipelineScansDto(
    IReadOnlyList<PipelineScanDto> Named, bool MayEdit, IReadOnlyList<PipelineScanSourceDto> Available, IReadOnlyList<string> Targets,
    double MostWarnOver);

/// <summary>Names a scan the repository's surveys are to be measured against.</summary>
/// <param name="Name">A name as a pipeline file gives one: lower-case letters, digits and single hyphens.</param>
/// <param name="CaveSurveyId">The scan's id.</param>
/// <param name="TargetId">The target whose survey is measured.</param>
/// <param name="WarnOver">In metres: when to warn; null for never.</param>
public sealed record PipelineScanRequest(string? Name, Guid CaveSurveyId, string? TargetId, double? WarnOver);

public sealed class PipelineScanRequestValidator : AbstractValidator<PipelineScanRequest>
{
    public PipelineScanRequestValidator()
    {
        RuleFor(x => x.Name).Must(PipelineNames.IsName)
            .WithMessage("A name starts with a lower-case letter and holds lower-case letters, digits and single hyphens, at most 40 characters.");
        RuleFor(x => x.CaveSurveyId).NotEqual(Guid.Empty).WithMessage("Choose a scan.");
        RuleFor(x => x.TargetId).NotEmpty().MaximumLength(PipelineNames.MaxLength).WithMessage("Choose the target the scan is of.");
        RuleFor(x => x.WarnOver).InclusiveBetween(PipelineScan.LeastWarnOverM, PipelineScan.MostWarnOverM)
            .WithMessage(FormattableString.Invariant(
                $"A warning can be asked for over {PipelineScan.LeastWarnOverM} to {PipelineScan.MostWarnOverM} metres: only stations with scanned rock within {PipelineScan.MostWarnOverM} metres are measured."));
    }
}

/// <summary>What has changed since the figures of a release's survey beside a scan were made, or since they were refused.</summary>
public enum PipelineScanAge
{
    /// <summary>Nothing that matters: what is said is of the scan as it is.</summary>
    Current,

    /// <summary>The scan has a newer version, or was prepared anew.</summary>
    ScanReplaced,

    /// <summary>The scan was placed, placed elsewhere, or taken off its place.</summary>
    ScanMoved,
}

/// <summary>How far a release's survey is from the rock of a scan.</summary>
/// <param name="CellM">The size of the cells the scan was reduced to: no distance is finer than about this.</param>
/// <param name="Stations">The stations compared.</param>
/// <param name="Covered">How many of them have scanned rock near them; the rest are in no other figure.</param>
/// <param name="NineOfTenM">Nine of ten of those are at most this far from rock; null when they are too few to say.</param>
/// <param name="WorstM">How far the furthest of them is.</param>
/// <param name="WorstStation">Its name.</param>
/// <param name="Legs">The legs looked at.</param>
/// <param name="LegsThrough">How many of them go through scanned rock; null when the scan is too coarse to tell.</param>
/// <param name="PlacedOnStations">How many stations the scan was placed on, of whichever survey.</param>
/// <param name="FittedStations">
/// How many of those this survey has, by name and where they were, and so are left out: they are near
/// rock because the scan was placed on them.
/// </param>
/// <param name="HeightShiftM">How much higher the scan lies, when nearly every station is off by the same height.</param>
public sealed record PipelineScanFiguresDto(
    double CellM, int Stations, int Covered, double? NineOfTenM, double? WorstM, string? WorstStation, int Legs, int? LegsThrough,
    int PlacedOnStations, int FittedStations, double? HeightShiftM);

/// <summary>One scan beside the survey of one target of a release.</summary>
/// <param name="Name">The name the scan was given; null where <see cref="PipelineScanDto.Name"/> is.</param>
/// <param name="TargetId">The target.</param>
/// <param name="WarnOver">In metres, when a warning was asked for.</param>
/// <param name="FromFile">The pipeline file names the scan.</param>
/// <param name="Scan">The scan; null in the one case <see cref="PipelineScanDto.Scan"/> tells, and then nothing below says anything.</param>
/// <param name="Status">Where the comparison has got to; null when none was made.</param>
/// <param name="ErrorCode">Why there are no figures.</param>
/// <param name="Figures">The figures, once there are any.</param>
/// <param name="Age">Whether the scan has changed since.</param>
/// <param name="Warned">Nine of ten stations are further from scanned rock than was asked for. It keeps nothing from being published.</param>
/// <param name="MayCompare">The caller may have it made, or made again, the scan prepared for it where it is not.</param>
/// <param name="FinishedAt">When the figures were made, or the refusal.</param>
public sealed record PipelineReleaseScanDto(
    string? Name,
    string TargetId,
    double? WarnOver,
    bool FromFile,
    PipelineScanSourceDto? Scan,
    ScanComparisonStatus? Status,
    string? ErrorCode,
    PipelineScanFiguresDto? Figures,
    PipelineScanAge Age,
    bool Warned,
    bool MayCompare,
    DateTimeOffset? FinishedAt);

/// <summary>Which target of the release a scan is to be put beside.</summary>
public sealed record PipelineReleaseScanQuery(string? Target);

public sealed class PipelineReleaseScanQueryValidator : AbstractValidator<PipelineReleaseScanQuery>
{
    public PipelineReleaseScanQueryValidator() =>
        RuleFor(x => x.Target).NotEmpty().MaximumLength(PipelineNames.MaxLength).WithMessage("Name the target.");
}
