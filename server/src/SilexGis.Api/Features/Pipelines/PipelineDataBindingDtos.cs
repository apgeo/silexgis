// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A roster person, by id and the label the caller is shown for them.</summary>
public sealed record CaverRefDto(Guid Id, string Label);

/// <summary>A trip, by id, title and date.</summary>
public sealed record TripRefDto(Guid Id, string Title, DateOnly Date);

/// <summary>
/// A name a survey gives, as the link keeps it: the survey's own text, how often and when it is
/// named, and what a person decided about it.
/// </summary>
/// <param name="Id">The row.</param>
/// <param name="Given">The given name as the export wrote it.</param>
/// <param name="Surname">The surname as the export wrote it.</param>
/// <param name="Sessions">Sessions that name it.</param>
/// <param name="FirstYear">The first year a dated session names it.</param>
/// <param name="LastYear">The last year a dated session names it.</param>
/// <param name="Match">
/// <c>matched</c>, <c>ambiguous</c> or <c>unmatched</c>, against the roster at the last reading — null
/// for a caller who may not read people, since it says whether a name is in the roster.
/// </param>
/// <param name="MatchRung">Which rung of the name ladder matched: <c>fullName</c>, <c>fullNameAnyOrder</c>, <c>givenAndInitial</c>, <c>initialAndSurname</c> or <c>givenName</c>.</param>
/// <param name="State"><c>open</c>, <c>bound</c> or <c>ignored</c>.</param>
/// <param name="Present">The newest reading still gives the name.</param>
/// <param name="Proposed">The one person the name matched; null for a caller who may not read people.</param>
/// <param name="Bound">The person it is bound to; null for a caller who may not read people.</param>
/// <param name="BoundGone">It was bound to somebody who was removed from the roster.</param>
/// <param name="UpdatedAt">When the row last changed.</param>
public sealed record SurveyPersonDto(
    Guid Id,
    string? Given,
    string? Surname,
    int Sessions,
    int? FirstYear,
    int? LastYear,
    string? Match,
    string? MatchRung,
    string State,
    bool Present,
    CaverRefDto? Proposed,
    CaverRefDto? Bound,
    bool BoundGone,
    DateTimeOffset UpdatedAt);

/// <summary>One person of a session's team.</summary>
/// <param name="PersonId">The survey's name it is.</param>
/// <param name="Role"><c>topo</c> or <c>explo</c>.</param>
/// <param name="Text">The name as the survey gives it.</param>
/// <param name="Bound">The roster person it is bound to; null for a caller who may not read people.</param>
public sealed record SessionPersonDto(Guid PersonId, string Role, string Text, CaverRefDto? Bound);

/// <summary>A session of a target's survey: its day, its survey, its lengths, its team, and the trip it is bound to.</summary>
/// <param name="Id">The row.</param>
/// <param name="TargetId">The target whose export gave it.</param>
/// <param name="SurveyPath">The survey's path, as the model spells it; empty for a session of the project as a whole.</param>
/// <param name="SurveyTitle">The survey's title.</param>
/// <param name="Title">The centreline's title.</param>
/// <param name="TopoDate">The day it was surveyed.</param>
/// <param name="ExploDate">The day it was explored.</param>
/// <param name="LengthM">Its length.</param>
/// <param name="SurfaceLengthM">Its length on the surface.</param>
/// <param name="DuplicateLengthM">Its length surveyed twice.</param>
/// <param name="Team">Who took part.</param>
/// <param name="State"><c>open</c>, <c>bound</c> or <c>ignored</c>.</param>
/// <param name="Present">The newest reading still gives it.</param>
/// <param name="Trip">The trip it is bound to, when the caller may read that trip.</param>
/// <param name="TripHidden">It is bound to a trip the caller may not read.</param>
/// <param name="UpdatedAt">When the row last changed.</param>
public sealed record SurveySessionDto(
    Guid Id,
    string TargetId,
    string SurveyPath,
    string? SurveyTitle,
    string? Title,
    DateOnly? TopoDate,
    DateOnly? ExploDate,
    decimal? LengthM,
    decimal? SurfaceLengthM,
    decimal? DuplicateLengthM,
    IReadOnlyList<SessionPersonDto> Team,
    string State,
    bool Present,
    TripRefDto? Trip,
    bool TripHidden,
    DateTimeOffset UpdatedAt);

/// <summary>A trip a session may be bound to: one that already lists the cave, on the session's day.</summary>
/// <param name="TripLogId">The trip.</param>
/// <param name="Title">Its title.</param>
/// <param name="Date">Its first day.</param>
/// <param name="DateEnd">Its last day, for a trip of several.</param>
/// <param name="PeopleInCommon">People bound in the session who took part in the trip.</param>
public sealed record TripSuggestionDto(Guid TripLogId, string Title, DateOnly Date, DateOnly? DateEnd, int PeopleInCommon);

/// <summary>
/// What the ordinary form for a new trip is filled in with from a survey session. Nothing is made
/// by asking: the trip is made when a person saves the form.
/// </summary>
/// <param name="Date">The day of the session; null when the survey gives none.</param>
/// <param name="Cave">The cave it surveyed.</param>
/// <param name="TitleMayNameCave">The cave's location is not protected, so a trip's title may name it.</param>
/// <param name="TripsThatDay">Trips the caller may read that list the cave on that day already.</param>
/// <param name="Sessions">The session asked about first, then the other open sessions of that day in that cave.</param>
public sealed record NewTripDraftDto(
    DateOnly? Date, FeatureRefDto Cave, bool TitleMayNameCave, int TripsThatDay, IReadOnlyList<NewTripSessionDto> Sessions);

/// <summary>One session a new trip may cover.</summary>
/// <param name="Id">The session.</param>
/// <param name="SurveyPath">The survey's path; empty for a session of the project as a whole.</param>
/// <param name="SurveyTitle">The survey's title.</param>
/// <param name="Title">The centreline's title.</param>
/// <param name="LengthM">Its length.</param>
/// <param name="People">The roster people its team is bound to; empty for a caller who may not read people.</param>
/// <param name="NotFilledIn">Names of its team, as the survey gives them, that fill nobody in.</param>
public sealed record NewTripSessionDto(
    Guid Id, string SurveyPath, string? SurveyTitle, string? Title, decimal? LengthM,
    IReadOnlyList<CaverRefDto> People, IReadOnlyList<string> NotFilledIn);

/// <summary>A page of the link's evidence of one kind, filtered by state.</summary>
/// <param name="State"><c>open</c>, <c>bound</c>, <c>ignored</c> or <c>gone</c> (no longer given by the survey); all when absent.</param>
/// <param name="Target">Only this target's rows, for sessions.</param>
/// <param name="Page">From 1.</param>
/// <param name="PageSize">Rows per page.</param>
public sealed record PipelineDataListQuery(
    [property: FromQuery(Name = "state")] string? State,
    [property: FromQuery(Name = "target")] string? Target,
    [property: FromQuery(Name = "page")] int? Page,
    [property: FromQuery(Name = "pageSize")] int? PageSize);

public sealed class PipelineDataListQueryValidator : AbstractValidator<PipelineDataListQuery>
{
    /// <summary>The states a list is filtered by.</summary>
    public static readonly string[] States = ["open", "bound", "ignored", "gone"];

    public PipelineDataListQueryValidator()
    {
        RuleFor(x => x.State).Must(s => s is null || States.Contains(s, StringComparer.Ordinal))
            .WithMessage("Choose open, bound, ignored or gone.");
        RuleFor(x => x.Target).MaximumLength(40).Matches("^[a-z](?:-?[a-z0-9])*$").When(x => x.Target is not null)
            .WithMessage("Name the target by its id in the pipeline file.");
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).When(x => x.Page is not null);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 200).When(x => x.PageSize is not null);
    }
}

/// <summary>What to do with a name the survey gives.</summary>
/// <param name="Action"><c>bind</c> (with <paramref name="CaverId"/>), <c>create</c> (with <paramref name="FullName"/>), <c>ignore</c> or <c>reopen</c>.</param>
/// <param name="CaverId">The roster person to bind it to.</param>
/// <param name="FullName">The name to add to the roster, then bind to.</param>
public sealed record PipelineDataPersonActRequest(string Action, Guid? CaverId, string? FullName);

public sealed class PipelineDataPersonActRequestValidator : AbstractValidator<PipelineDataPersonActRequest>
{
    public PipelineDataPersonActRequestValidator()
    {
        RuleFor(x => x.Action).Must(a => a is "bind" or "create" or "ignore" or "reopen")
            .WithMessage("Choose bind, create, ignore or reopen.");
        RuleFor(x => x.CaverId).NotNull().When(x => x.Action == "bind").WithMessage("Say whom to bind the name to.");
        RuleFor(x => x.CaverId).Null().When(x => x.Action != "bind").WithMessage("Only bind takes a person.");
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200).When(x => x.Action == "create").WithMessage("Give the name to add to the roster.");
        RuleFor(x => x.FullName).Null().When(x => x.Action != "create").WithMessage("Only create takes a name.");
    }
}

/// <summary>What to do with a session of the survey.</summary>
/// <param name="Action"><c>bind</c> (with <paramref name="TripLogId"/>), <c>unbind</c>, <c>ignore</c> or <c>reopen</c>.</param>
/// <param name="TripLogId">The trip to bind it to: one that lists the target's cave already.</param>
public sealed record PipelineDataSessionActRequest(string Action, Guid? TripLogId);

public sealed class PipelineDataSessionActRequestValidator : AbstractValidator<PipelineDataSessionActRequest>
{
    public PipelineDataSessionActRequestValidator()
    {
        RuleFor(x => x.Action).Must(a => a is "bind" or "unbind" or "ignore" or "reopen")
            .WithMessage("Choose bind, unbind, ignore or reopen.");
        RuleFor(x => x.TripLogId).NotNull().When(x => x.Action == "bind").WithMessage("Say which trip to bind the session to.");
        RuleFor(x => x.TripLogId).Null().When(x => x.Action != "bind").WithMessage("Only bind takes a trip.");
    }
}
