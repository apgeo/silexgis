// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.ActivityLog;
using SilexGis.Api.Common;
using SilexGis.Domain.Activity;
using SilexGis.Infrastructure.Activity;

namespace SilexGis.Api.Features.ActivityLog;

/// <summary>
/// A page the browser opened: its address with every id replaced by <c>:id</c>, and the record it
/// shows when it shows one.
/// </summary>
public sealed record PageOpenedReport(string Page, string? TargetType, Guid? TargetId);

/// <summary>Whether pages are being kept at all, so a browser told no can stop asking for a while.</summary>
public sealed record PageOpenedAnswer(bool Keep);

public sealed class PageOpenedReportValidator : AbstractValidator<PageOpenedReport>
{
    public PageOpenedReportValidator()
    {
        // An address shape, not free text: what a browser can put here is kept in the log.
        RuleFor(x => x.Page).NotEmpty().MaximumLength(120)
            .Matches("^/[A-Za-z0-9:/_.-]*$").WithMessage("A page is an address on this site, with ids as :id.");
        RuleFor(x => x.TargetType).MaximumLength(40).Matches("^[a-z0-9-]*$");
    }
}

public static class ActivityPageEndpoints
{
    /// <summary>The operation every page-opened act is kept under; the page itself is in its data.</summary>
    public const string Operation = "pageOpened";

    public static RouteGroupBuilder MapActivityPageEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/activity/pages", Opened)
            .WithTags("Activity")
            .WithValidation<PageOpenedReport>()
            .WithSummary("Tells the activity log which page the caller's browser opened, when pages are kept.");
        return api;
    }

    private static Results<Ok<PageOpenedAnswer>, UnauthorizedHttpResult> Opened(
        PageOpenedReport report, HttpContext http, ActivityRecorder recorder, TimeProvider time)
    {
        if (http.User.Identity?.IsAuthenticated != true) return TypedResults.Unauthorized();

        var set = recorder.Switches;
        if (set.PagesOpened)
        {
            // The page goes in the data rather than in the operation's name: the names are a short
            // table every act points into, and what a browser sends must not be able to grow it.
            recorder.Record(new ActivityRecord(
                time.GetUtcNow(), recorder.Who(http), ActivityRecorder.Where(http, set), ActivityKind.PageOpened, Operation)
            {
                Tab = ActivityRecorder.TabOf(http),
                TargetType = report.TargetType,
                TargetId = report.TargetId,
                TraceId = ActivityRecorder.TraceIdOf(http),
                Data = JsonSerializer.Serialize(new { page = report.Page }),
            });
        }

        return TypedResults.Ok(new PageOpenedAnswer(set.PagesOpened));
    }
}
