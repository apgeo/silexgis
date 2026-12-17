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
/// A project carries no rights of its own; its cave decides, as for the cave's survey models.
/// Seeing a project — its address, its builds and why they failed — needs what seeing the cave's
/// survey needs, because a build's messages can quote the project and a Therion project holds fixed
/// points. Linking, changing, removing and building need Write on the cave as well. A project the
/// caller may not see is not found; one they may see but not change is forbidden.
/// </para>
/// <para>
/// Off, every route but the status answers not-found, as if it were not there.
/// </para>
/// </remarks>
public static class PipelineEndpoints
{
    public const string NotFoundCode = "pipeline_project.not_found";
    public const string CaveNotFoundCode = "cave.not_found";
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
            .AddEndpointFilter<EnabledFilter>();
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
            .AddEndpointFilter<EnabledFilter>();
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
            .WithSummary("Unlinks a repository. The survey it built, and every version of it, stay with the cave.");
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
            settings.Enabled && settings.AllowLocalRepositories));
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

        var cave = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct);
        if (cave is null)
        {
            return ApiProblems.NotFound(CaveNotFoundCode);
        }

        var writable = await SurveyModelAccess.WritableAsync(access, ctx, cave, ct);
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

        var cave = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct);
        if (cave is null)
        {
            return ApiProblems.NotFound(CaveNotFoundCode);
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, cave, ct))
        {
            return ApiProblems.Forbidden();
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
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await WritableProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Project!;
        var branch = request.Branch.Trim();
        var url = request.RepositoryUrl.Trim();
        if (!string.Equals(project.RepositoryUrl, url, StringComparison.Ordinal) || !string.Equals(project.Branch, branch, StringComparison.Ordinal))
        {
            // Another repository or branch is another history: its head is built at the next look.
            project.LastSeenCommit = null;
            project.PollErrorCode = null;
        }

        // A token is sent only to the server it was given for. Moving the address to another
        // server forgets it unless a new one comes with the move: otherwise anybody who may change
        // the cave could point the address at a server of theirs and be sent somebody else's token.
        var anotherServer = !SameServer(project.RepositoryUrl, url);

        project.Name = request.Name.Trim();
        project.RepositoryUrl = url;
        project.Branch = branch;
        Apply(project, request, tokens);
        if (anotherServer && string.IsNullOrEmpty(request.Token))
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

        var found = await WritableProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        db.PipelineProjects.Remove(found.Project!);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> BuildAsync(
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

        var found = await WritableProjectAsync(db, access, protection, ctx, id, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (await PipelineBuilds.BusyAsync(db, id, ct))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }

        var run = PipelineBuilds.Queue(db, found.Project!, PipelineTrigger.Manual, commit: null, ctx.UserId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }
        return TypedResults.Accepted($"/api/v1/pipeline-projects/{id}/runs", ToDto(run, []));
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

        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (project is null || await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, project.CaveFeatureId, ct) is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var take = Math.Clamp(limit ?? 20, 1, MaxRuns);
        var runs = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == id)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(take)
            .ToListAsync(ct);
        var runIds = runs.Select(r => r.Id).ToList();
        var steps = (await db.PipelineStepRuns.AsNoTracking()
                .Where(s => runIds.Contains(s.PipelineRunId))
                .ToListAsync(ct))
            .ToLookup(s => s.PipelineRunId);
        return TypedResults.Ok<IReadOnlyList<PipelineRunDto>>([.. runs.Select(r => ToDto(r, steps[r.Id]))]);
    }

    private sealed record FoundProject(PipelineProject? Project, ProblemHttpResult? Problem);

    private static async Task<FoundProject> WritableProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid id, CancellationToken ct)
    {
        var project = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == id, ct);
        var cave = project is null ? null : await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, project.CaveFeatureId, ct);
        if (project is null || cave is null)
        {
            return new FoundProject(null, ApiProblems.NotFound(NotFoundCode));
        }

        return await SurveyModelAccess.WritableAsync(access, ctx, cave, ct)
            ? new FoundProject(project, null)
            : new FoundProject(null, ApiProblems.Forbidden());
    }

    private static bool SameServer(string before, string after) =>
        Uri.TryCreate(before, UriKind.Absolute, out var a)
        && Uri.TryCreate(after, UriKind.Absolute, out var b)
        && string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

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

    private static PipelineRunDto ToDto(PipelineRun r, IEnumerable<PipelineStepRun> steps) =>
        new(
            r.Id,
            r.Trigger,
            r.Ref,
            r.CommitSha,
            r.Status,
            r.ErrorCode,
            r.ErrorMessage,
            r.SurveyUploadId,
            r.PlanSchema,
            r.CreatedAt,
            r.StartedAt,
            r.FinishedAt,
            [.. steps.OrderBy(s => s.Position).Select(s => new PipelineStepDto(
                s.StepId, s.StepType, s.Position, s.Status, s.Attempt, s.ToolVersion, s.ErrorCode, s.StartedAt, s.FinishedAt))]);

    /// <summary>Answers not-found for every route of a switched-off feature.</summary>
    private sealed class EnabledFilter(IOptions<PipelineOptions> options) : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            options.Value.Enabled
                ? next(context)
                : ValueTask.FromResult<object?>(ApiProblems.NotFound(DisabledCode));
    }
}
