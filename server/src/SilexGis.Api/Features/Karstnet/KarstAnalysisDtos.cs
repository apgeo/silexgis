// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;

namespace SilexGis.Api.Features.Karstnet;

/// <summary>What may be asked about one cave's passage network, and what was.</summary>
/// <param name="Enabled">Whether this installation runs the karstnet worker; false still lists earlier results.</param>
/// <param name="WorkerRunning">Whether the worker shows itself to be running; while it does not, what is asked for waits.</param>
/// <param name="Measured">Whether the cave has a measured passage network; without one nothing can be asked.</param>
/// <param name="MayRun">Whether this reader may ask for an analysis, by the installation's setting.</param>
/// <param name="MayPickStations">Whether this reader may name stations: only one who may see the cave's exact location.</param>
/// <param name="SurveyModelId">The survey the figures are about; null for a reader who may not see the cave's surveys.</param>
/// <param name="Stations">How many stations its network has.</param>
/// <param name="ConfirmAboveSeconds">An analysis expected to take longer has to be asked for with <c>confirmed</c>.</param>
/// <param name="Kinds">Every analysis, with its cost for this network at the default parameters.</param>
/// <param name="Analyses">What was asked for so far, newest first.</param>
public sealed record KarstAnalysesDto(
    bool Enabled,
    bool WorkerRunning,
    bool Measured,
    bool MayRun,
    bool MayPickStations,
    Guid? SurveyModelId,
    int Stations,
    double ConfirmAboveSeconds,
    IReadOnlyList<KarstAnalysisKindDto> Kinds,
    IReadOnlyList<KarstAnalysisDto> Analyses);

/// <param name="EstimatedSeconds">Roughly how long the worker needs.</param>
/// <param name="TooLarge">Whether the network is larger than this analysis is run on, with whatever parameters.</param>
public sealed record KarstAnalysisKindDto(
    string Kind, KarstAnalysisParameters Defaults, double EstimatedSeconds, bool TooLarge);

/// <param name="Parameters">What it was asked with; the stations' names are left out for a reader who may not see the cave's exact location.</param>
/// <param name="FailureCode">Why there is no result; null otherwise.</param>
/// <param name="Mine">Whether this reader asked for it.</param>
/// <param name="MayDelete">Whether this reader may call it off or delete it.</param>
/// <param name="HasDetails">Whether there is an answer leg by leg or station by station that this reader may ask for.</param>
public sealed record KarstAnalysisDto(
    Guid Id,
    string Kind,
    KarstAnalysisParameters Parameters,
    KarstAnalysisStatus Status,
    string? FailureCode,
    KarstAnalysisResult? Result,
    string? KarstnetVersion,
    bool Mine,
    bool MayDelete,
    bool HasDetails,
    DateTime CreatedAt,
    DateTime? ComputedAt);

/// <summary>
/// An analysis leg by leg or station by station, placed on the survey. Only for a reader who may see the
/// cave's exact location.
/// </summary>
/// <param name="Legs">The legs of the network with the figure each is drawn by; empty for the clean-up.</param>
/// <param name="WallShots">Clean-up: legs that look like wall shots nobody marked, from the station to the shot's end.</param>
/// <param name="Joints">Clean-up: two pieces of the survey near each other.</param>
/// <param name="Loops">Clean-up: a dead end near a place it is a long way round from.</param>
public sealed record KarstAnalysisDetailsDto(
    string Kind,
    IReadOnlyList<KarstDrawnLegDto> Legs,
    IReadOnlyList<KarstStationPairDto> WallShots,
    IReadOnlyList<KarstStationPairDto> Joints,
    IReadOnlyList<KarstStationPairDto> Loops);

/// <param name="Line">The leg's two ends, each a longitude and a latitude.</param>
/// <param name="Value">The share of the flow, the number of the sector, or the size of the passage in metres; null where the leg has none.</param>
/// <param name="From">The station at its one end, as the 3D viewer spells it.</param>
/// <param name="To">The station at the other.</param>
/// <param name="Low">For an estimate, the least the figure may be instead; null otherwise.</param>
/// <param name="High">The most.</param>
public sealed record KarstDrawnLegDto(
    IReadOnlyList<IReadOnlyList<double>> Line, double? Value, string From, string To, double? Low = null, double? High = null);

/// <param name="DistanceM">How far apart the two are; null for a wall shot.</param>
public sealed record KarstStationPairDto(string From, string To, double? DistanceM);

/// <summary>An analysis asked for.</summary>
/// <param name="Kind">Which one.</param>
/// <param name="Parameters">What to run it with; a member left out takes its default.</param>
/// <param name="Confirmed">Whether whoever asks was told it takes long.</param>
public sealed record KarstAnalysisRequest(string Kind, KarstAnalysisParameters? Parameters = null, bool Confirmed = false);

public sealed class KarstAnalysisRequestValidator : AbstractValidator<KarstAnalysisRequest>
{
    public KarstAnalysisRequestValidator() =>
        RuleFor(x => x).Custom((request, context) =>
        {
            foreach (var (member, problem) in KarstAnalysisRules.Problems(request.Kind ?? "", request.Parameters))
            {
                context.AddFailure(member == "kind" ? member : $"parameters.{member}", problem);
            }
        });
}
