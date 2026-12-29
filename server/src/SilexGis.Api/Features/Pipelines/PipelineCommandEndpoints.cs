// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The switch that lets one repository's own commands run on this server. A full administrator's
/// alone: whoever may change the link, or the cave, could otherwise let themselves run commands on a
/// machine that is not theirs.
/// </summary>
internal static class PipelineCommandEndpoints
{
    public const string NotOfferedCode = "pipeline_commands.not_offered";
    public const string ConfirmationRequiredCode = "pipeline_commands.confirmation_required";

    internal static RouteGroupBuilder MapPipelineCommandEndpoints(this RouteGroupBuilder api)
    {
        api.MapPut("/pipeline-projects/{id:guid}/commands", SetAsync)
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithName("setPipelineCommands")
            .WithValidation<PipelineCommandsRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Allows the commands the repository's pipeline file gives to run in the images this server offers, or stops allowing them. Full administrators only; allowing has to be confirmed, and is answered 409 pipeline_commands.not_offered where the server offers no image. A change of the repository or its branch takes it back.");
        return api;
    }

    private static async Task<Results<Ok<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> SetAsync(
        Guid id,
        PipelineCommandsRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IAppSettingsService settings,
        IOptions<PipelineOptions> options,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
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

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        if (request.Allowed && !options.Value.ShellImages.Any(i => i.Usable))
        {
            return ApiProblems.Conflict(NotOfferedCode, "This server offers no image commands could run in.");
        }

        // The row is held as the settings route holds it, so that a change of the repository and this
        // are made one after the other, and the administrator allows the repository they were shown.
        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.PipelineProjects, id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } changed)
        {
            return changed;
        }

        // Asked by the right to see it, which reads the row untracked: the one that is changed is read here.
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == id, ct);
        Set(db, project, request.Allowed, ctx.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(await PipelineEndpoints.AnswerAsync(
            db, access, protection, settings, ctx, await userAccessor.GetAsync(ct), project, found.Cave!, shares, ct));
    }

    /// <summary>
    /// Sets the switch on <paramref name="project"/>, tracked, with the row of the change history that
    /// says who did and what it was; nothing when it is so already. The caller saves.
    /// </summary>
    internal static void Set(SilexGisDbContext db, PipelineProject project, bool allowed, Guid by, DateTimeOffset at)
    {
        if (project.CommandsAllowed == allowed)
        {
            return;
        }

        project.CommandsAllowed = allowed;
        project.CommandsAllowedBy = allowed ? by : null;
        project.CommandsAllowedAt = allowed ? at : null;
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = by,
            Action = AuditActions.PermissionChanged,
            EntityType = nameof(PipelineProject),
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string?>>
            {
                ["commandsAllowed"] = new() { ["old"] = allowed ? "false" : "true", ["new"] = allowed ? "true" : "false" },
            }),
        });
    }
}
