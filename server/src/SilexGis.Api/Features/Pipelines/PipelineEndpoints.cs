// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Git repositories linked to caves and built into versions of a survey of the cave: experimental,
/// and offered only where the installation switches it on.
/// </summary>
/// <remarks>
/// <para>
/// A project carries no rights of its own; its cave decides, through <see cref="PipelineAccess"/>.
/// A project the caller may not see is not found; one they may see but not change is forbidden.
/// The routes of a build — its steps, its log, stopping it and running it again — are in
/// <see cref="PipelineRunEndpoints"/>.
/// </para>
/// <para>
/// Off, every route but the status answers not-found, as if it were not there.
/// </para>
/// </remarks>
public static class PipelineEndpoints
{
    public const string NotFoundCode = PipelineAccess.ProjectNotFoundCode;
    public const string CaveNotFoundCode = PipelineAccess.CaveNotFoundCode;
    public const string BusyCode = "pipeline_project.busy";
    public const string DisabledCode = "pipeline.disabled";
    public const int MaxRuns = 50;

    public static RouteGroupBuilder MapPipelineEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/pipelines/status", StatusAsync)
            .WithTags("Pipelines")
            .WithName("getPipelineStatus")
            .WithSummary("Whether repository builds are offered here, and whether they are compiled.");

        var caves = api.MapGroup("/caves/{caveId:guid}/pipeline-projects")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        caves.MapGet("/", ListAsync)
            .WithName("listPipelineProjects")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repositories linked to a cave.");
        caves.MapPost("/", CreateAsync)
            .WithName("createPipelineProject")
            .WithValidation<PipelineProjectRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Links a repository to a cave; its branch is watched and built into a survey of the cave.");

        var projects = api.MapGroup("/pipeline-projects")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        projects.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updatePipelineProject")
            .WithValidation<PipelineProjectRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Changes a linked repository's settings; the token is replaced only when one is given.");
        projects.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deletePipelineProject")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Unlinks a repository. The survey it built, and every version of it, stay with the cave. Refused while a build of it has not ended: stop the build first.");
        projects.MapPost("/{id:guid}/builds", BuildAsync)
            .WithName("buildPipelineProject")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Builds the head of the repository's branch now.");
        projects.MapGet("/{id:guid}/runs", RunsAsync)
            .WithName("listPipelineRuns")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repository's builds, newest first, with their steps.");

        api.MapPipelineRunEndpoints();
        return api;
    }

    private static async Task<Results<Ok<PipelineStatusDto>, UnauthorizedHttpResult>> StatusAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<PipelineOptions> options,
        ISurveyCompiler compiler,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is null)
        {
            return TypedResults.Unauthorized();
        }

        var settings = options.Value;
        return TypedResults.Ok(new PipelineStatusDto(
            settings.Enabled,
            settings.Enabled && compiler.IsAvailable && compiler.Confined,
            settings.Enabled && settings.PollInterval > TimeSpan.Zero ? (int)Math.Ceiling(settings.PollInterval.TotalMinutes) : 0,
            settings.Enabled && settings.AllowLocalRepositories,
            PipelineRunEndpoints.FileSchemaName));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineProjectDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid caveId,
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

        var found = await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, caveId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var writable = await PipelineAccess.MayChangeAsync(access, ctx, found.Cave!, ct);
        var projects = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.CaveFeatureId == caveId)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);
        return TypedResults.Ok<IReadOnlyList<PipelineProjectDto>>([.. projects.Select(p => ToDto(p, writable))]);
    }

    private static async Task<Results<Created<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        Guid caveId,
        PipelineProjectRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IPipelineTokenProtector tokens,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ChangeCaveAsync(db, access, protection, ctx, caveId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = new PipelineProject
        {
            CaveFeatureId = caveId,
            Name = request.Name.Trim(),
            RepositoryUrl = request.RepositoryUrl.Trim(),
            Branch = request.Branch.Trim(),
            CreatedBy = ctx.UserId,
        };
        Apply(project, request, tokens);
        db.PipelineProjects.Add(project);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/pipeline-projects/{project.Id}", ToDto(project, writable: true));
    }

    private static async Task<Results<Ok<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        PipelineProjectRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IPipelineTokenProtector tokens,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ChangeProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var branch = request.Branch.Trim();
        var url = request.RepositoryUrl.Trim();
        if (!string.Equals(project.RepositoryUrl, url, StringComparison.Ordinal) || !string.Equals(project.Branch, branch, StringComparison.Ordinal))
        {
            // Another repository or branch is another history: its head is built at the next look,
            // and the builds made before cannot be run again — a retry builds the stored snapshot of
            // the commit it names, which is the old repository's. The stamp is compared with the
            // builds' creation times, which the save stamps from the wall clock: the injected clock
            // is the system's here, as it is wherever the two are compared.
            project.LastSeenCommit = null;
            project.PollErrorCode = null;
            project.SourceChangedAt = clock.GetUtcNow();
        }

        // A token is used only for the repository it was given for. Any change of the address
        // forgets it unless a new one comes with the change: otherwise anybody who may change the
        // cave could point the address at a server of theirs and be sent somebody else's token, or
        // at another repository on the same server that the token can read and they cannot, and
        // read it through the build's log, sources and outputs.
        var anotherRepository = !string.Equals(project.RepositoryUrl, url, StringComparison.Ordinal);

        project.Name = request.Name.Trim();
        project.RepositoryUrl = url;
        project.Branch = branch;
        Apply(project, request, tokens);
        if (anotherRepository && string.IsNullOrEmpty(request.Token))
        {
            project.ProtectedToken = null;
        }
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToDto(project, writable: true));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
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

        var found = await PipelineAccess.ChangeProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // A build under way is stopped first: unlinking under it would leave its steps writing
        // into rows that are gone.
        if (await PipelineBuilds.BusyAsync(db, id, ct))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet; stop it first.");
        }

        db.PipelineProjects.Remove(found.Value!);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> BuildAsync(
        Guid id,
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

        var found = await PipelineAccess.ChangeProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (await PipelineBuilds.BusyAsync(db, id, ct))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }

        var run = PipelineBuilds.Queue(db, found.Value!, PipelineTrigger.Manual, commit: null, ctx.UserId, clock);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }
        return TypedResults.Accepted($"/api/v1/pipeline-runs/{run.Id}", PipelineRunMapping.Queued(db, run));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineRunDto>>, UnauthorizedHttpResult, ProblemHttpResult>> RunsAsync(
        Guid id,
        int? limit,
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

        var found = await PipelineAccess.SeeProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var take = Math.Clamp(limit ?? 20, 1, MaxRuns);
        var runs = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == id)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(take)
            .ToListAsync(ct);
        var may = await PipelineRunMapping.MayActAsync(db, access, ctx, found.Cave!, id, ct);
        return TypedResults.Ok(await PipelineRunMapping.ToDtosAsync(db, runs, may, ct));
    }

    private static void Apply(PipelineProject project, PipelineProjectRequest request, IPipelineTokenProtector tokens)
    {
        project.Username = string.IsNullOrWhiteSpace(request.Username) ? null : request.Username.Trim();
        if (request.ClearToken)
        {
            project.ProtectedToken = null;
        }
        else if (!string.IsNullOrEmpty(request.Token))
        {
            project.ProtectedToken = tokens.Protect(request.Token.Trim());
        }

        project.Definition = PipelineDefinition.Default(PipelineDefinition.RelativePath(request.Thconfig)!, request.Scale).ToJson();
        project.Watching = request.Watching;
    }

    private static PipelineProjectDto ToDto(PipelineProject p, bool writable)
    {
        var definition = PipelineDefinition.Parse(p.Definition);
        return new PipelineProjectDto(
            p.Id,
            p.CaveFeatureId,
            p.CaveSurveyId,
            p.Name,
            p.RepositoryUrl,
            p.Branch,
            p.Username,
            p.ProtectedToken is not null,
            definition?.Inputs.Thconfig ?? "",
            definition?.Inputs.Scale,
            p.Watching,
            p.LastSeenCommit,
            p.LastPolledAt,
            p.PollErrorCode,
            writable,
            p.CreatedAt);
    }
}
