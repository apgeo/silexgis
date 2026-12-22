// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A linked repository's survey data: what each target's reading stands at, allowing the reading a
/// repository's own file asks for, and reading again.
/// </summary>
/// <remarks>
/// <para>
/// Reading starts a table of people's names matched against the roster, so it is something the
/// server does for a link only once a person agreed to it. A definition kept in SilexGIS is agreed to
/// by saving it; a repository's own file asks, and somebody with the right to change the link allows
/// it once per target.
/// </para>
/// <para>
/// In order: the link's floor and See (or Edit), then the act. Nothing here answers a coordinate.
/// </para>
/// </remarks>
internal static class PipelineDataEndpoints
{
    internal static RouteGroupBuilder MapPipelineDataEndpoints(this RouteGroupBuilder api)
    {
        var data = api.MapGroup("/pipeline-projects/{id:guid}/data")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        data.MapGet("", GetAsync)
            .WithName("getPipelineData")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("What the reading of the repository's survey data stands at, per target: asked, allowed, the kinds read, the export's last reading and its counts.");
        data.MapPost("/allow", AllowAsync)
            .WithName("allowPipelineData")
            .WithValidation<PipelineDataAllowRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Allows the reading of one target's survey data that the repository's file asks for, once; queues it when a publication is live. Refused with pipeline_data.not_asked when nothing is asked.");
        data.MapPost("/read", ReadAsync)
            .WithName("readPipelineData")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Reads the survey data of each allowed target from its live publication again, even when nothing changed.");
        return api;
    }

    private static async Task<Results<Ok<PipelineDataDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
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

        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, found.Value!, ct);
        return TypedResults.Ok(await PipelineDataMapping.ToDtoAsync(db, found.Value!, floor, ct));
    }

    private static async Task<Results<Ok<PipelineDataDto>, UnauthorizedHttpResult, ProblemHttpResult>> AllowAsync(
        Guid id,
        PipelineDataAllowRequest request,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var state = await PipelineDataReads.StateAsync(db, project.Id, request.Target, ct);
        if (state.AllowedAt is not null || (state.Status != PipelineDataStatus.Asked && !await AsksAsync(db, project.Id, request.Target, ct)))
        {
            return ApiProblems.Conflict(DataOutCodes.Data.NotAsked, "Nothing asks for the reading of that target's survey data, or it is allowed already.");
        }

        Allow(db, project, state, ctx.UserId, clock.GetUtcNow(), "allowed");
        await PipelineDataReads.QueueLiveAsync(db, project.Id, [request.Target], again: false, ct);
        await db.SaveChangesAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        return TypedResults.Ok(await PipelineDataMapping.ToDtoAsync(db, project, floor, ct));
    }

    private static async Task<Results<Accepted<PipelineDataDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReadAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var published = await PublishedDataTargetsAsync(db, project.Id, ct);
        if (published.Count == 0)
        {
            return ApiProblems.Conflict(DataOutCodes.Data.NothingPublished, "No target's survey data is published.");
        }

        var queued = await PipelineDataReads.QueueLiveAsync(db, project.Id, published, again: true, ct);
        if (queued.Count == 0)
        {
            return ApiProblems.Conflict(DataOutCodes.Data.NotAllowed, "The reading of the survey data is allowed for no target that publishes it.");
        }

        await db.SaveChangesAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        return TypedResults.Accepted((string?)null, await PipelineDataMapping.ToDtoAsync(db, project, floor, ct));
    }

    /// <summary>
    /// The settings were saved: each target whose definition, kept in SilexGIS, reads its survey's
    /// data is allowed by that save — the person who saved it has the right to change the link — and
    /// is read at once when a publication is Live. Adds to the context; the caller saves.
    /// </summary>
    /// <remarks>
    /// A definition that no longer reads data takes nothing back: what was read stays, and a later
    /// definition that reads it again needs nobody's word.
    /// </remarks>
    internal static async Task SettingsSavedAsync(
        SilexGisDbContext db, PipelineTemplateStore templates, PipelineProject project, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(templates);
        if (JsonNode.Parse(project.Definition) is not JsonObject root)
        {
            return;
        }

        var catalogue = await templates.CatalogueForAsync(root, ct);
        var definition = PipelineFileValidator.Validate(root, null, null, catalogue, templates.Limits).Definition;
        foreach (var target in definition?.Targets ?? [])
        {
            if (target.Outputs?.Any(o => o.Publish?.To == PublishDefaults.Data) != true)
            {
                continue;
            }

            var state = await PipelineDataReads.StateAsync(db, project.Id, target.Id, ct);
            if (state.AllowedAt is not null)
            {
                continue;
            }

            Allow(db, project, state, userId, now, "saved");
            await PipelineDataReads.QueueLiveAsync(db, project.Id, [target.Id], again: false, ct);
        }
    }

    /// <summary>Stamps the target's reading allowed by <paramref name="userId"/> and writes it into the link's history.</summary>
    private static void Allow(SilexGisDbContext db, PipelineProject project, PipelineDataState state, Guid userId, DateTimeOffset now, string how)
    {
        state.AllowedAt = now;
        state.AllowedBy = userId;
        if (state.Status == PipelineDataStatus.Asked)
        {
            state.Status = PipelineDataStatus.Never;
        }

        db.AuditEntries.Add(new AuditEntry
        {
            UserId = userId,
            Action = AuditActions.SurveyDataAllowed,
            EntityType = PipelineOwnership.AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, string> { ["target"] = state.TargetId, ["how"] = how }),
        });
    }

    /// <summary>Whether the target's Live release reads its survey's data.</summary>
    private static async Task<bool> AsksAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct) =>
        (await PublishedDataTargetsAsync(db, projectId, ct)).Contains(targetId, StringComparer.Ordinal);

    /// <summary>The targets whose Live release has an output read as data.</summary>
    private static async Task<IReadOnlyList<string>> PublishedDataTargetsAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        var targets = new List<string>();
        foreach (var live in await Infrastructure.Pipelines.Releases.PipelineReleases.LiveAsync(db, projectId, ct))
        {
            if ((await PipelineDataReads.DataOutputsAsync(db, live.ReleaseId, ct)).ContainsKey(live.TargetId))
            {
                targets.Add(live.TargetId);
            }
        }

        return targets;
    }
}
