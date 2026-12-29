// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>The period of the charts, and for the installation's the machine they are about.</summary>
/// <param name="Days">How many days back, today included: 7, 30, 90 or 364; 30 when not given.</param>
public sealed record PipelineChartsQuery(int? Days)
{
    public const int DefaultDays = 30;

    public static readonly int[] Periods = [7, 30, 90, 364];

    /// <summary>Beyond a quarter a row is a week: a year of single days is too narrow to draw or read.</summary>
    public static int DaysPerRow(int days) => days > 90 ? 7 : 1;
}

public sealed class PipelineChartsQueryValidator : AbstractValidator<PipelineChartsQuery>
{
    public PipelineChartsQueryValidator() =>
        RuleFor(x => x.Days).Must(d => d is null || PipelineChartsQuery.Periods.Contains(d.Value))
            .WithMessage("The period is 7, 30, 90 or 364 days.");
}

/// <summary>The same with a machine.</summary>
/// <param name="Machine">The name steps keep of where they ran, as the answer lists it; every build when not given.</param>
public sealed record PipelineAdminChartsQuery(int? Days, string? Machine);

public sealed class PipelineAdminChartsQueryValidator : AbstractValidator<PipelineAdminChartsQuery>
{
    public PipelineAdminChartsQueryValidator()
    {
        RuleFor(x => x.Days).Must(d => d is null || PipelineChartsQuery.Periods.Contains(d.Value))
            .WithMessage("The period is 7, 30, 90 or 364 days.");
        RuleFor(x => x.Machine).MaximumLength(200);
    }
}

/// <summary>What a chart's days count.</summary>
public enum PipelineChartUnit
{
    /// <summary>Builds, by the day each ended.</summary>
    Builds = 0,

    /// <summary>Attempts of steps on one machine, by the day each ended.</summary>
    Steps = 1,
}

/// <summary>The figures of builds, a row a day, for drawing.</summary>
/// <param name="Unit">Whether the days count builds or steps.</param>
/// <param name="From">The first day, UTC.</param>
/// <param name="To">The last day: today, UTC.</param>
/// <param name="OldestBuild">
/// When the oldest build still kept ended; null when there is none. Builds older than what is kept are
/// removed with their figures, so days before this say nothing rather than "no builds".
/// </param>
/// <param name="DaysPerRow">How many days one row stands for: 1, or 7 for the longest period.</param>
/// <param name="Rows">The whole period, oldest first, days with nothing included.</param>
public sealed record PipelineChartsDto(
    PipelineChartUnit Unit, DateOnly From, DateOnly To, DateTimeOffset? OldestBuild, int DaysPerRow, IReadOnlyList<PipelineChartDay> Rows);

/// <summary>The installation's figures, with the machines its steps ran on.</summary>
public sealed record PipelineAdminChartsDto(PipelineChartsDto Charts, IReadOnlyList<PipelineChartMachine> Machines);

/// <summary>
/// The figures of repository builds over time: results, waits, times, memory, processor time and stored
/// bytes a day — of the whole installation or one machine for whoever may read the queue, and of one
/// repository for whoever may see its builds.
/// </summary>
/// <remarks>
/// The installation's answer names no cave, repository or person, as the queue's does not: it holds
/// numbers, days and the names of build machines, which the queue's answer has too. A repository's
/// answer is counted over the builds its caller is listed and no others — one made over a cave they may
/// not place is left out, or the counts would tell of it — and names no machine.
/// </remarks>
public static class PipelineChartEndpoints
{
    /// <summary>The most machines the answer lists.</summary>
    public const int MaxMachines = 50;

    internal static RouteGroupBuilder MapPipelineChartEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/admin/pipelines/charts", InstallationAsync)
            .WithTags("Admin")
            .WithName("getPipelineCharts")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithValidation<PipelineAdminChartsQuery>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Builds a day over a period, by result, with their waits, times, memory, processor time and stored bytes; with a machine, the steps it ran. Requires Read on the Jobs domain. Names no cave, repository or person.");
        api.MapGet("/pipelines/{id:guid}/charts", RepositoryAsync)
            .WithTags("Pipelines")
            .WithName("getPipelineProjectCharts")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithValidation<PipelineChartsQuery>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The same for one linked repository, over the builds the caller may see.");
        return api;
    }

    private static async Task<Results<Ok<PipelineAdminChartsDto>, UnauthorizedHttpResult, ProblemHttpResult>> InstallationAsync(
        [AsParameters] PipelineAdminChartsQuery query,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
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

        var (from, to, step) = Period(query.Days, clock);
        var machine = string.IsNullOrEmpty(query.Machine) ? null : query.Machine;
        var days = machine is null
            ? await PipelineChartsSql.BuildsAsync(db, from, to, step, null, ct)
            : await PipelineChartsSql.StepsOfAsync(db, from, to, step, machine, ct);
        var oldest = await db.PipelineRuns.AsNoTracking().MinAsync(r => r.FinishedAt, ct);
        return TypedResults.Ok(new PipelineAdminChartsDto(
            new PipelineChartsDto(machine is null ? PipelineChartUnit.Builds : PipelineChartUnit.Steps, from, to, oldest, step, days),
            await PipelineChartsSql.MachinesAsync(db, from, to, MaxMachines, ct)));
    }

    private static async Task<Results<Ok<PipelineChartsDto>, UnauthorizedHttpResult, ProblemHttpResult>> RepositoryAsync(
        Guid id,
        [AsParameters] PipelineChartsQuery query,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The builds that ended and are still kept: as many as the limit on kept builds lets there be.
        var (from, to, step) = Period(query.Days, clock);
        var rows = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == id && r.FinishedAt != null)
            .Select(r => new { r.Id, r.FinishedAt, r.CoveredCaves })
            .ToListAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, found.Value!, ct);
        var seen = new List<Guid>(rows.Count);
        DateTimeOffset? oldest = null;
        foreach (var row in rows)
        {
            if (await floor.OpensAsync(row.CoveredCaves, ct))
            {
                seen.Add(row.Id);
                oldest = oldest is null || row.FinishedAt < oldest ? row.FinishedAt : oldest;
            }
        }

        return TypedResults.Ok(new PipelineChartsDto(
            PipelineChartUnit.Builds, from, to, oldest, step, await PipelineChartsSql.BuildsAsync(db, from, to, step, seen, ct)));
    }

    private static (DateOnly From, DateOnly To, int Step) Period(int? days, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var asked = days ?? PipelineChartsQuery.DefaultDays;
        return (today.AddDays(1 - asked), today, PipelineChartsQuery.DaysPerRow(asked));
    }
}
