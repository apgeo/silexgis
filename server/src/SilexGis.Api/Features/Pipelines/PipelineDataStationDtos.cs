// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>An entrance or a continuation point of the register, by id and name.</summary>
public sealed record FeatureRefDto(Guid Id, string? Name);

/// <summary>
/// A station of the survey flagged as an entrance or a lead, or a lead drawn on one of its maps, with
/// what the register holds near it.
/// Names and whole metres only: no coordinate of the station, of the cave or of anything near it.
/// </summary>
/// <param name="Id">The row.</param>
/// <param name="TargetId">The target whose model the station is of.</param>
/// <param name="Kind"><c>entrance</c> or <c>lead</c>.</param>
/// <param name="Source"><c>station</c>, or <c>drawing</c> for a continuation drawn on a map: its place is its nearest station's, so approximate.</param>
/// <param name="StationName">The station's name as the model has it; for a drawn lead the station near it, empty when that is not known.</param>
/// <param name="Text">What the surveyor wrote beside it, as plain text.</param>
/// <param name="ExploredM">How far a drawn lead was explored without being surveyed, in metres.</param>
/// <param name="SurveyPath">The survey the station belongs to, as the model spells it.</param>
/// <param name="Present">The station still carries its flag in the model the evidence is taken from, and that model is published.</param>
/// <param name="State"><c>open</c>, <c>bound</c> or <c>ignored</c>.</param>
/// <param name="Verdict">For an open row of a placed survey: <c>matches</c>, <c>near</c>, <c>far</c> or <c>new</c>.</param>
/// <param name="Nearest">For an open row: the nearest thing of its kind the caller may place.</param>
/// <param name="DistanceM">The distance to <paramref name="Nearest"/>, or for a bound row to the bound thing, in whole metres.</param>
/// <param name="CaveDistanceM">The distance to the cave's own point, in whole metres.</param>
/// <param name="Bound">The entrance or point it is bound to, when the caller may read it.</param>
/// <param name="BoundGone">It was bound to something that was deleted since.</param>
/// <param name="Move">
/// For a station bound to an entrance: <c>available</c> when the caller can move the entrance to it, or why
/// not — <c>no_right</c>, <c>not_georeferenced</c> or <c>station_gone</c>.
/// </param>
/// <param name="UpdatedAt">When the row last changed.</param>
public sealed record StationEvidenceDto(
    Guid Id,
    string TargetId,
    string Kind,
    string Source,
    string StationName,
    string? Text,
    decimal? ExploredM,
    string? SurveyPath,
    bool Present,
    string State,
    string? Verdict,
    FeatureRefDto? Nearest,
    int? DistanceM,
    int? CaveDistanceM,
    FeatureRefDto? Bound,
    bool BoundGone,
    string? Move,
    DateTimeOffset UpdatedAt);

/// <summary>A place in degrees, with its altitude in metres when known.</summary>
public sealed record EntrancePlaceDto(double Longitude, double Latitude, decimal? AltitudeM);

/// <summary>
/// What moving an entrance to the survey's place would change. The one answer about a repository's
/// survey data that carries a position, given only to somebody who may edit and exactly place the
/// entrance — and the cave, for its main one.
/// </summary>
/// <param name="Entrance">The entrance.</param>
/// <param name="IsMain">It is the cave's main one: the cave's own point moves with it.</param>
/// <param name="From">Where the register has it.</param>
/// <param name="To">Where the survey has it.</param>
/// <param name="DistanceM">Between the two, in metres on the ground.</param>
/// <param name="Epsg">The survey's coordinate system; null when the compile gave no number for it.</param>
/// <param name="Far">Further than a survey is ordinarily off: the move has to be confirmed a second time.</param>
/// <param name="Seen">Carried back by the move, which is refused when either place changed since.</param>
public sealed record EntranceMoveDto(
    FeatureRefDto Entrance, bool IsMain, EntrancePlaceDto From, EntrancePlaceDto To, double DistanceM, int? Epsg, bool Far, string Seen);

/// <summary>Moves the entrance a station is bound to to the station's place.</summary>
/// <param name="Seen">What the preview answered.</param>
/// <param name="ConfirmFar">The person was told the two places are far apart, and moves it anyway.</param>
public sealed record PipelineDataStationMoveRequest(string Seen, bool? ConfirmFar);

public sealed class PipelineDataStationMoveRequestValidator : AbstractValidator<PipelineDataStationMoveRequest>
{
    public PipelineDataStationMoveRequestValidator() =>
        RuleFor(x => x.Seen).NotEmpty().MaximumLength(64).WithMessage("Say which move was shown.");
}

/// <summary>A page of the stations of one kind, filtered by target and state.</summary>
public sealed record PipelineDataStationsQuery(
    [property: FromQuery(Name = "kind")] string? Kind,
    [property: FromQuery(Name = "state")] string? State,
    [property: FromQuery(Name = "target")] string? Target,
    [property: FromQuery(Name = "page")] int? Page,
    [property: FromQuery(Name = "pageSize")] int? PageSize);

public sealed class PipelineDataStationsQueryValidator : AbstractValidator<PipelineDataStationsQuery>
{
    public PipelineDataStationsQueryValidator()
    {
        RuleFor(x => x.State).Must(s => s is null || PipelineDataListQueryValidator.States.Contains(s, StringComparer.Ordinal))
            .WithMessage("Choose open, bound, ignored or gone.");
        RuleFor(x => x.Target).MaximumLength(40).Matches("^[a-z](?:-?[a-z0-9])*$").When(x => x.Target is not null)
            .WithMessage("Name the target by its id in the pipeline file.");
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).When(x => x.Page is not null);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 200).When(x => x.PageSize is not null);
    }
}

/// <summary>What to do with a flagged station.</summary>
/// <param name="Action"><c>bind</c> (with <paramref name="FeatureId"/>), <c>create</c> (with <paramref name="Name"/>), <c>ignore</c>, <c>unbind</c> or <c>reopen</c>.</param>
/// <param name="FeatureId">The entrance or continuation point to bind it to.</param>
/// <param name="Name">The name of the entrance or point to make at the station.</param>
/// <param name="ConfirmFar">The person saw that the survey places the station far from the cave, and makes it anyway.</param>
public sealed record PipelineDataStationActRequest(string Action, Guid? FeatureId, string? Name, bool? ConfirmFar);

public sealed class PipelineDataStationActRequestValidator : AbstractValidator<PipelineDataStationActRequest>
{
    public PipelineDataStationActRequestValidator()
    {
        RuleFor(x => x.Action).Must(a => a is "bind" or "create" or "ignore" or "unbind" or "reopen")
            .WithMessage("Choose bind, create, ignore, unbind or reopen.");
        RuleFor(x => x.FeatureId).NotNull().When(x => x.Action == "bind").WithMessage("Say what to bind the station to.");
        RuleFor(x => x.FeatureId).Null().When(x => x.Action != "bind").WithMessage("Only bind takes an entrance or a point.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200).When(x => x.Action == "create").WithMessage("Give the name of what to add.");
        RuleFor(x => x.Name).Null().When(x => x.Action != "create").WithMessage("Only create takes a name.");
        RuleFor(x => x.ConfirmFar).Null().When(x => x.Action != "create").WithMessage("Only create is confirmed.");
    }
}

/// <summary>Takes the station evidence of a target from another of its published models.</summary>
/// <param name="Target">The target.</param>
/// <param name="Output">The output the model is published as.</param>
/// <param name="Preview">Change nothing; answer how many bound stations that model does not have.</param>
public sealed record PipelineDataStationSourceRequest(string Target, string Output, bool? Preview);

public sealed class PipelineDataStationSourceRequestValidator : AbstractValidator<PipelineDataStationSourceRequest>
{
    public PipelineDataStationSourceRequestValidator()
    {
        RuleFor(x => x.Target).NotEmpty().MaximumLength(40).Matches("^[a-z](?:-?[a-z0-9])*$")
            .WithMessage("Name the target by its id in the pipeline file.");
        RuleFor(x => x.Output).NotEmpty().MaximumLength(64).WithMessage("Name the output by its id in the pipeline file.");
    }
}

/// <summary>What taking the station evidence from another model answered.</summary>
/// <param name="BoundMissing">Bound stations the model does not have, which show as gone once it is taken.</param>
/// <param name="Data">The link's survey data after the change; null for a preview.</param>
public sealed record PipelineDataStationSourceDto(int BoundMissing, PipelineDataDto? Data);
