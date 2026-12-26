// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Karstnet;

/// <summary>How the optional karstnet worker stands, and what its checks of the network figures found.</summary>
/// <param name="Enabled">Whether this installation is set up with the worker; false leaves everything else empty.</param>
/// <param name="WorkerRunning">Whether the worker gave a sign of life in the last few minutes.</param>
/// <param name="WorkerSeenAt">Its last sign of life; null when none was ever seen.</param>
/// <param name="KarstnetVersion">The karstnet release it runs; null when no worker ever announced itself.</param>
/// <param name="Waiting">Checks queued or running.</param>
/// <param name="Measured">Surveys whose passage network this application has measured.</param>
/// <param name="Agree">Of those, the ones every figure of which karstnet confirms.</param>
/// <param name="Differ">The ones with at least one figure karstnet gives differently.</param>
/// <param name="Failed">The ones karstnet could not measure.</param>
/// <param name="Unchecked">The ones never checked since they were last read.</param>
/// <param name="Surveys">The surveys that differ or failed, newest check first, at most a hundred; only those of caves whose exact location the caller may see.</param>
/// <param name="HiddenSurveys">How many of them belong to other caves.</param>
public sealed record KarstnetStatusDto(
    bool Enabled,
    bool WorkerRunning,
    DateTimeOffset? WorkerSeenAt,
    string? KarstnetVersion,
    int Waiting,
    int Measured,
    int Agree,
    int Differ,
    int Failed,
    int Unchecked,
    IReadOnlyList<KarstnetSurveyDto> Surveys,
    int HiddenSurveys);

/// <summary>One survey the check has something to say about.</summary>
/// <param name="FailureCode">Why karstnet could not measure it; null when it could.</param>
/// <param name="Differences">The figures that differ; empty when it could not be measured.</param>
public sealed record KarstnetSurveyDto(
    Guid SurveyModelId,
    string SurveyModelName,
    Guid CaveId,
    string? CaveName,
    string KarstnetVersion,
    DateTime CheckedAt,
    string? FailureCode,
    IReadOnlyList<KarstnetDifferenceDto> Differences);

/// <param name="Figure">The figure, by karstnet's name of it.</param>
/// <param name="Ours">This application's value; null when it leaves the figure undefined.</param>
/// <param name="Karstnet">karstnet's value; null when it leaves the figure undefined.</param>
public sealed record KarstnetDifferenceDto(string Figure, double? Ours, double? Karstnet);

public static class KarstnetAdminEndpoints
{
    private const int Listed = 100;

    public static RouteGroupBuilder MapKarstnetAdminEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/admin/karstnet", StatusAsync)
            .WithName("getKarstnetStatus")
            .WithTags("Admin")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("How the optional karstnet worker stands and which surveys' network figures it does not confirm; requires Read on the Jobs domain. Names only surveys of caves whose exact location the caller may see and counts the rest.");
        return api;
    }

    private static async Task<Results<Ok<KarstnetStatusDto>, UnauthorizedHttpResult, ProblemHttpResult>> StatusAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<KarstnetOptions> options,
        KarstnetHandoff handoff,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        if (!options.Value.Enabled)
        {
            return TypedResults.Ok(new KarstnetStatusDto(false, false, null, null, 0, 0, 0, 0, 0, 0, [], 0));
        }

        var worker = handoff.ReadWorker();
        var measured = await db.SurveyTopologies.CountAsync(ct);
        var outcomes = await db.SurveyTopologyReferences.AsNoTracking()
            .GroupBy(r => r.Outcome)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        int Of(KarstReferenceOutcome outcome) => outcomes.GetValueOrDefault(outcome);
        var waiting = await db.ProcessingJobs.CountAsync(
            j => j.Kind == ProcessingJobKinds.KarstReferenceReading
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running), ct);

        var readable = db.Features.VisibleTo(ctx, db.Features, db.FeatureSetMembers).Where(f => f.DeletedAt == null);
        var unconfirmed =
            from r in db.SurveyTopologyReferences.AsNoTracking()
            where r.Outcome != KarstReferenceOutcome.Agrees
            join m in db.SurveyModels.AsNoTracking() on r.SurveyModelId equals m.Id
            join f in readable on m.CaveFeatureId equals f.Id
            select new { Check = r, ModelName = m.Name, CaveId = f.Id, CaveName = f.Name };

        // A survey's name is closed with its file: both are for who may place the cave.
        var located = await protection.ExactViewIdsAsync(ctx, await unconfirmed.Select(x => x.CaveId).Distinct().ToListAsync(ct), ct);
        unconfirmed = unconfirmed.Where(x => located.Contains(x.CaveId));
        var shown = await unconfirmed.CountAsync(ct);
        var rows = await unconfirmed.OrderByDescending(x => x.Check.CheckedAt).Take(Listed).ToListAsync(ct);

        return TypedResults.Ok(new KarstnetStatusDto(
            true,
            worker?.Alive ?? false,
            worker?.SeenAt,
            worker?.KarstnetVersion,
            waiting,
            measured,
            Of(KarstReferenceOutcome.Agrees),
            Of(KarstReferenceOutcome.Differs),
            Of(KarstReferenceOutcome.Failed),
            Math.Max(0, measured - outcomes.Values.Sum()),
            [.. rows.Select(x => new KarstnetSurveyDto(
                x.Check.SurveyModelId,
                x.ModelName,
                x.CaveId,
                x.CaveName,
                x.Check.KarstnetVersion,
                x.Check.CheckedAt,
                x.Check.FailureCode,
                [.. (JsonSerializer.Deserialize<List<KarstFigureDifference>>(x.Check.Differences, JsonSerializerOptions.Web) ?? [])
                    .Select(d => new KarstnetDifferenceDto(d.Figure, d.Ours, d.Reference))]))],
            Math.Max(0, Of(KarstReferenceOutcome.Differs) + Of(KarstReferenceOutcome.Failed) - shown)));
    }
}
