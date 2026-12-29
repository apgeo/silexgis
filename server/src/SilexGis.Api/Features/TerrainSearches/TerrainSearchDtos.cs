// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GroundSearch;

namespace SilexGis.Api.Features.TerrainSearches;

/// <summary>What a search of one kind over an area would start from.</summary>
/// <param name="CellMeters">
/// The finest cell worth asking for that the area can be searched whole at, or null when the area is
/// too large for this kind of search.
/// </param>
/// <param name="Refusal">
/// Why this kind cannot be searched for over this area, or null: <c>no_elevation</c>,
/// <c>too_coarse</c>, <c>resolution_unknown</c> or <c>area_too_large</c>.
/// </param>
public sealed record TerrainSearchStartDto(
    TerrainSearchKind Kind, double? CellMeters, TerrainSearchParameters? Parameters, string? Refusal);

/// <summary>What there is to search over an area, and what to start from.</summary>
/// <param name="Available">Whether this installation runs the program the search needs.</param>
/// <param name="ResolutionM">The ground spacing of the elevation there, in metres, or null when there is none.</param>
/// <param name="ResolutionStated">Whether the elevation states that spacing itself.</param>
/// <param name="Coarse">Whether it is so coarse that only the largest sinkholes can be found.</param>
/// <param name="MaxCells">The most cells one search may hold, a margin around the area included.</param>
public sealed record TerrainSearchOptionsDto(
    bool Available,
    string? UnavailableReason,
    double? ResolutionM,
    bool ResolutionStated,
    bool Coarse,
    double? VerticalAccuracyM,
    double MinCellMeters,
    double MaxCellMeters,
    long MaxCells,
    IReadOnlyList<TerrainSearchStartDto> Starts);

/// <summary>How many candidates of a search stand where.</summary>
public sealed record TerrainSearchCountsDto(int New, int Accepted, int Rejected, int Unsure);

/// <summary>One search, as its asker or a full administrator sees it.</summary>
/// <param name="Coarse">Whether the elevation read was so coarse that only the largest sinkholes could be found.</param>
/// <param name="FoundCount">How many met the thresholds. More than are listed when the list was cut.</param>
/// <param name="CanUndo">Whether features made from it can still be taken back.</param>
/// <param name="AreaDeleted">
/// Whether the area it was made over has been deleted. The search can then only be deleted: its
/// candidates are read and decided by nobody.
/// </param>
/// <param name="Mine">Whether the reader asked for it, and so decides its candidates.</param>
public sealed record TerrainSearchDto(
    Guid Id,
    TerrainSearchKind Kind,
    Guid AreaFeatureId,
    string? AreaName,
    double CellMeters,
    TerrainSearchParameters? Parameters,
    TerrainSearchStatus Status,
    string? ErrorCode,
    string? Message,
    Guid? TerrainBuildId,
    double? ResolutionM,
    bool ResolutionStated,
    bool Coarse,
    string? ToolVersion,
    int FoundCount,
    TerrainSearchCountsDto Counts,
    bool CanUndo,
    bool AreaDeleted,
    bool Mine,
    string? RequestedByName,
    DateTimeOffset? ComputedAt,
    DateTimeOffset CreatedAt);

/// <summary>A sinkhole or entrance already recorded at a candidate, one the reader may place exactly.</summary>
public sealed record TerrainRecordedDto(Guid Id, string? Name, bool IsEntrance);

/// <summary>One candidate. Lengths in metres, areas in square metres.</summary>
/// <param name="FeatureId">The feature made from it, while the reader may read it.</param>
/// <param name="DrainedM2">The ground draining to it; only for entrances, like the score and its three parts.</param>
/// <param name="Recorded">What is recorded there already, of what the reader may place exactly.</param>
public sealed record TerrainCandidateDto(
    Guid Id,
    int Number,
    Guid? ParentId,
    TerrainCandidateKind Kind,
    GeoJsonGeometry Outline,
    double Longitude,
    double Latitude,
    double DepthM,
    double RimElevationM,
    double FloorElevationM,
    double AreaM2,
    double PerimeterM,
    double Roundness,
    double? LongAxisM,
    double? ShortAxisM,
    double? LongAxisAzimuthDegrees,
    double? VolumeM3,
    double SteepnessDegrees,
    bool TouchesEdge,
    double? DrainedM2,
    double? DepthScore,
    double? SteepnessScore,
    double? DrainageScore,
    double? Score,
    TerrainCandidateState State,
    DateTimeOffset? DecidedAt,
    Guid? FeatureId,
    IReadOnlyList<TerrainRecordedDto> Recorded);

/// <summary>The candidates of a search, in the order they are numbered.</summary>
/// <param name="RecordedChecked">
/// False when the area holds too many recorded features to look through, so that no candidate is
/// marked as recorded whether it is or not.
/// </param>
/// <param name="RecordedWithinM">How near an outline a recorded feature has to be to be marked, in metres.</param>
public sealed record TerrainCandidateListDto(
    IReadOnlyList<TerrainCandidateDto> Candidates, bool RecordedChecked, double RecordedWithinM);

/// <summary>Where one candidate stands after a decision.</summary>
public sealed record TerrainCandidateDecisionDto(
    Guid Id, TerrainCandidateState State, DateTimeOffset? DecidedAt, Guid? FeatureId);

/// <summary>What a decision did.</summary>
/// <param name="Changed">How many candidates it changed; fewer than were named when some stood differently already.</param>
/// <param name="Candidates">Where every named candidate stands now, or every candidate when none were named.</param>
/// <param name="Search">The search with its counts as they are now.</param>
public sealed record TerrainDecisionResultDto(
    int Changed, IReadOnlyList<TerrainCandidateDecisionDto> Candidates, TerrainSearchDto Search);

/// <summary>A search asked for.</summary>
/// <param name="CellMeters">The size of a cell on the ground, in metres.</param>
public sealed record TerrainSearchRequest(
    TerrainSearchKind Kind, Guid AreaFeatureId, double CellMeters, TerrainSearchParameters Parameters);

/// <summary>Candidates set aside or put back.</summary>
/// <param name="State">New, rejected or unsure; accepting is a request of its own because it makes features.</param>
public sealed record TerrainReviewRequest(IReadOnlyList<Guid> CandidateIds, TerrainCandidateState State);

/// <summary>Candidates to make features of, and what those features are given.</summary>
public sealed record TerrainAcceptRequest(
    IReadOnlyList<Guid> CandidateIds, Visibility Visibility, Guid? CavingGroupId, bool LocationProtected);

/// <summary>Features to take back.</summary>
/// <param name="CandidateIds">The candidates they were made from, or null for everything accepted from the search.</param>
public sealed record TerrainUndoRequest(IReadOnlyList<Guid>? CandidateIds);

public sealed class TerrainSearchRequestValidator : AbstractValidator<TerrainSearchRequest>
{
    public TerrainSearchRequestValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.AreaFeatureId).NotEmpty();
        RuleFor(x => x.CellMeters)
            .Must(m => double.IsFinite(m)
                && m >= TerrainSearchRules.MinCellMeters && m <= TerrainSearchRules.MaxCellMeters)
            .WithMessage(FormattableString.Invariant(
                $"A cell is between {TerrainSearchRules.MinCellMeters} and {TerrainSearchRules.MaxCellMeters} metres."));
        RuleFor(x => x.Parameters).Custom((parameters, context) =>
        {
            if (TerrainSearchRules.ParametersProblem(context.InstanceToValidate.Kind, parameters) is { } problem)
            {
                context.AddFailure(problem);
            }
        });
    }
}

public sealed class TerrainReviewRequestValidator : AbstractValidator<TerrainReviewRequest>
{
    public TerrainReviewRequestValidator()
    {
        RuleFor(x => x.CandidateIds).NamesCandidates();
        RuleFor(x => x.State).IsInEnum().NotEqual(TerrainCandidateState.Accepted)
            .WithMessage("Candidates are accepted by the accept request, which makes features of them.");
    }
}

public sealed class TerrainAcceptRequestValidator : AbstractValidator<TerrainAcceptRequest>
{
    public TerrainAcceptRequestValidator()
    {
        RuleFor(x => x.CandidateIds).NamesCandidates();
        RuleFor(x => x.Visibility).IsInEnum();
    }
}

public sealed class TerrainUndoRequestValidator : AbstractValidator<TerrainUndoRequest>
{
    public TerrainUndoRequestValidator() =>
        RuleFor(x => x.CandidateIds!).NamesCandidates().When(x => x.CandidateIds is not null);
}

internal static class TerrainSearchValidation
{
    /// <summary>The most candidates one decision may name.</summary>
    public const int MaxAtOnce = 500;

    public static IRuleBuilderOptions<T, IReadOnlyList<Guid>> NamesCandidates<T>(
        this IRuleBuilder<T, IReadOnlyList<Guid>> rule) =>
        rule.NotNull()
            .Must(ids => ids is { Count: > 0 and <= MaxAtOnce })
            .WithMessage(FormattableString.Invariant($"Name between 1 and {MaxAtOnce} candidates."));
}
