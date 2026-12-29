// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Joins;
using Joins = SilexGis.Infrastructure.Pipelines.Joins.PipelineJoins;

namespace SilexGis.Api.Features.PipelineJoins;

/// <summary>
/// Joining a survey of SilexGIS to the Therion project of a linked repository: read both, choose the
/// stations, check, try as a build, and download the changed files. Nothing here writes to a
/// repository.
/// </summary>
/// <remarks>
/// A join is its maker's alone: another person's is not found, for administrators too. Every route
/// asks the maker's rights again (<see cref="PipelineJoinRights"/>), so a right taken away closes the
/// join at the next request, with the answer an id that never existed gets.
/// </remarks>
public static class PipelineJoinEndpoints
{
    public const string NotFoundCode = "pipeline_join.not_found";
    public const string ProjectNotFoundCode = "pipeline_project.not_found";
    public const string UploadNotFoundCode = "survey_upload.not_found";
    public const string CaveNotLinkedCode = "pipeline_join.cave_not_linked";
    public const string NoTherionSourceCode = "pipeline_join.no_therion_source";
    public const string TooManyOpenCode = "pipeline_join.too_many_open";
    public const string OutOfDateCode = "pipeline_join.out_of_date";
    public const string NotReadyCode = "pipeline_join.not_ready";
    public const string NotCheckedCode = "pipeline_join.not_checked";
    public const string StoppedCode = "pipeline_join.stopped";
    public const string TooSoonCode = "pipeline_join.too_soon";
    public const string BusyCode = "pipeline_project.busy";
    public const string TrialNeedsCompilerCode = "pipeline_join.trial_needs_compiler";
    public const string RepositoryChangedCode = "pipeline_join.repository_changed";
    public const string DisabledCode = "pipeline_join.disabled";

    /// <summary>How many stations one page of the list holds.</summary>
    public const int StationsPerPage = 50;

    /// <summary>The longest text the station list is searched by.</summary>
    private const int MaxSearchLength = 200;

    public static RouteGroupBuilder MapPipelineJoinEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // Not behind the filter: it is asked by the page of every upload, where joining may be off.
        api.MapGet("/survey-uploads/{id:guid}/join-targets", TargetsAsync)
            .WithTags("PipelineJoins")
            .WithName("listSurveyUploadJoinTargets")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The linked repositories the caller may join this upload's survey to. An empty list gives no reason: none qualifies, the survey's cave is not placed exactly for the caller, or joining is switched off.");

        var joins = api.MapGroup("/pipeline-joins")
            .WithTags("PipelineJoins")
            .AddEndpointFilter<PipelineJoinsEnabledFilter>();
        joins.MapGet("/uploads", UploadsAsync)
            .WithName("listPipelineJoinUploads")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The surveys of a linked repository's caves the caller may join to its project, the newest first.");
        joins.MapPost("/", CreateAsync)
            .WithName("createPipelineJoin")
            .WithValidation<CreatePipelineJoinRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Starts joining a survey to a linked repository's project, or answers the caller's join of the two that is open already. Nothing is written to the repository.");
        joins.MapGet("/", ListAsync)
            .WithName("listPipelineJoins")
            .WithSummary("The caller's own open joins, the newest first.");
        joins.MapGet("/{id:guid}", GetAsync)
            .WithName("getPipelineJoin")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One of the caller's own joins: where it stands, what was asked for, what was found, and its builds.");
        joins.MapGet("/{id:guid}/stations", StationsAsync)
            .WithName("listPipelineJoinStations")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The stations of one of the two surveys, new or project, by name, fifty at a time, the suggested ones first. No coordinates.");
        joins.MapGet("/{id:guid}/places", PlacesAsync)
            .WithName("listPipelineJoinPlaces")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Where the new survey can be read from, for the present request, the best first.");
        joins.MapPut("/{id:guid}/request", ChangeAsync)
            .WithName("changePipelineJoinRequest")
            .WithValidation<ChangePipelineJoinRequest>()
            .WithMetadata(new RequestSizeLimitAttribute(4 * JoinRequest.MaxBytes))
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Replaces what a join asks for and starts its check; refused when it was made from another revision than the present one.");
        joins.MapPost("/{id:guid}/refresh", RefreshAsync)
            .WithName("refreshPipelineJoin")
            .WithValidation<RefreshPipelineJoinRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Reads the branch's newest commit again and checks the same request on it; at most once a minute.");
        joins.MapGet("/{id:guid}/diff", DiffAsync)
            .WithName("getPipelineJoinDiff")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What a join changes, as a patch cut after 256 KiB.");
        joins.MapPost("/{id:guid}/trial", TryAsync)
            .WithName("tryPipelineJoin")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Builds the project once with the join in it: a trial build, marked as one, that makes no version of the survey.");
        joins.MapGet("/{id:guid}/comparison", ComparisonAsync)
            .WithName("getPipelineJoinComparison")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The project before the join, the new survey and the two joined, in figures.");
        joins.MapGet("/{id:guid}/download", DownloadAsync)
            .WithName("downloadPipelineJoin")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The changed files, a patch and a note on how to apply them, as a zip.");
        joins.MapDelete("/{id:guid}", RemoveAsync)
            .WithName("deletePipelineJoin")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Removes a join with its files and its trial builds.");
        return api;
    }

    private static async Task<Results<Ok<List<PipelineJoinTargetDto>>, UnauthorizedHttpResult, ProblemHttpResult>> TargetsAsync(
        Guid id,
        SilexGisDbContext db,
        PipelineJoinRights rights,
        IOptions<PipelineOptions> pipelines,
        IOptions<PipelineJoinOptions> joins,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var upload = await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (upload is null || !await rights.OpensAsync(ctx, upload, ct))
        {
            return ApiProblems.NotFound(UploadNotFoundCode);
        }

        var targets = new List<PipelineJoinTargetDto>();
        if (PipelineJoinOptions.Offered(pipelines.Value, joins.Value)
            && await rights.PlacesAsync(ctx, upload.CaveFeatureId, ct)
            && await PipelineJoinRights.WithTherionSource(db).AnyAsync(u => u.Id == id, ct))
        {
            var now = clock.GetUtcNow();
            var open = await db.PipelineJoins.AsNoTracking()
                .Where(j => j.RequestedBy == ctx.UserId && j.SurveyUploadId == id && j.ExpiresAt > now)
                .Select(j => new { j.PipelineProjectId, j.Id })
                .ToListAsync(ct);
            foreach (var project in await rights.CoveringAsync(upload.CaveFeatureId, ct))
            {
                if (await rights.CheckAsync(ctx, project, upload, ct) == PipelineJoinVerdict.Allowed)
                {
                    targets.Add(new PipelineJoinTargetDto(
                        project.Id, project.Name, project.Branch, open.FirstOrDefault(j => j.PipelineProjectId == project.Id)?.Id));
                }
            }
        }

        return TypedResults.Ok(targets);
    }

    private static async Task<Results<Ok<List<PipelineJoinUploadDto>>, UnauthorizedHttpResult, ProblemHttpResult>> UploadsAsync(
        Guid projectId, SilexGisDbContext db, PipelineJoinRights rights, IAccessContextAccessor accessAccessor, TimeProvider clock, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        switch (project is null ? PipelineJoinVerdict.ProjectHidden : await rights.CheckAsync(ctx, project, ct))
        {
            case PipelineJoinVerdict.Allowed:
                break;
            case PipelineJoinVerdict.Forbidden:
                return ApiProblems.Forbidden();
            default:
                return ApiProblems.NotFound(ProjectNotFoundCode);
        }

        // Allowed: the caller places every cave of the link, so every upload of those caves is theirs to see.
        var caves = (await PipelineCaves.CoveredAsync(db, project!, ct)).ToArray();
        var uploads = await PipelineJoinRights.WithTherionSource(db)
            .Where(u => caves.Contains(u.CaveFeatureId))
            .OrderByDescending(u => u.VersionAt)
            .ThenByDescending(u => u.Id)
            .Take(MaxUploads)
            .Select(u => new { u.Id, u.SurveyTitle, u.VersionAt, u.CaveFeatureId, CaveName = db.Features.Where(f => f.Id == u.CaveFeatureId).Select(f => f.Name).FirstOrDefault() })
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        var open = await db.PipelineJoins.AsNoTracking()
            .Where(j => j.RequestedBy == ctx.UserId && j.PipelineProjectId == projectId && j.ExpiresAt > now)
            .Select(j => new { j.SurveyUploadId, j.Id })
            .ToListAsync(ct);
        return TypedResults.Ok(uploads
            .Select(u => new PipelineJoinUploadDto(
                u.Id, u.SurveyTitle, u.VersionAt, u.CaveFeatureId, u.CaveName, open.FirstOrDefault(j => j.SurveyUploadId == u.Id)?.Id))
            .ToList());
    }

    private static async Task<Results<Accepted<PipelineJoinDto>, Ok<PipelineJoinDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        CreatePipelineJoinRequest request,
        SilexGisDbContext db,
        PipelineJoinRights rights,
        Joins joins,
        PipelineJoinMapping mapping,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProjectId, ct);
        if (project is null || await rights.CheckAsync(ctx, project, ct) == PipelineJoinVerdict.ProjectHidden)
        {
            return ApiProblems.NotFound(ProjectNotFoundCode);
        }

        var upload = await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UploadId, ct);
        switch (upload is null ? PipelineJoinVerdict.UploadHidden : await rights.CheckAsync(ctx, project, upload, ct))
        {
            case PipelineJoinVerdict.Allowed:
                break;
            case PipelineJoinVerdict.ProjectHidden:
                return ApiProblems.NotFound(ProjectNotFoundCode);
            case PipelineJoinVerdict.UploadHidden:
                return ApiProblems.NotFound(UploadNotFoundCode);
            case PipelineJoinVerdict.CaveNotLinked:
                return ApiProblems.Conflict(CaveNotLinkedCode, "This repository is not linked to the cave of the survey.");
            default:
                return ApiProblems.Forbidden();
        }

        if (!await PipelineJoinRights.WithTherionSource(db).AnyAsync(u => u.Id == upload!.Id, ct))
        {
            return ApiProblems.UnprocessableContent(NoTherionSourceCode, "This upload holds no Therion survey to join.");
        }

        StartedJoin started;
        try
        {
            started = await joins.StartAsync(ctx.UserId, project, upload!, request.TargetId, ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsGoneMeanwhile(e))
        {
            return ApiProblems.NotFound(ProjectNotFoundCode);
        }

        if (started.Join is not { } join)
        {
            return ApiProblems.Conflict(
                TooManyOpenCode,
                started.TooManyOfPerson
                    ? "You have as many joins open as one person may; remove one first."
                    : "This repository has as many joins open as it may; one has to be removed first.",
                "scope",
                started.TooManyOfPerson ? "person" : "project");
        }

        var answer = await mapping.ToDtoAsync(ctx, new OwnJoin(join, project, upload!), ct);
        return started.Existed
            ? TypedResults.Ok(answer)
            : TypedResults.Accepted($"/api/v1/pipeline-joins/{join.Id}", answer);
    }

    private static async Task<Results<Ok<List<PipelineJoinListItemDto>>, UnauthorizedHttpResult>> ListAsync(
        Guid? projectId, SilexGisDbContext db, PipelineJoinRights rights, IAccessContextAccessor accessAccessor, TimeProvider clock, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var now = clock.GetUtcNow();
        var ids = await db.PipelineJoins.AsNoTracking()
            .Where(j => j.RequestedBy == ctx.UserId && j.ExpiresAt > now && (projectId == null || j.PipelineProjectId == projectId))
            .OrderByDescending(j => j.CreatedAt)
            .ThenByDescending(j => j.Id)
            .Select(j => j.Id)
            .ToListAsync(ct);
        var items = new List<PipelineJoinListItemDto>();
        foreach (var id in ids)
        {
            if (await rights.OwnAsync(ctx, id, ct) is { } own)
            {
                items.Add(new PipelineJoinListItemDto(
                    id, own.Project.Id, own.Project.Name, own.Upload.Id, own.Upload.SurveyTitle, own.Join.State, own.Join.CreatedAt, own.Join.ExpiresAt));
            }
        }

        return TypedResults.Ok(items);
    }

    private static async Task<Results<Ok<PipelineJoinDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, PipelineJoinRights rights, Joins joins, PipelineJoinMapping mapping, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        return await rights.OwnAsync(ctx, id, ct) is { } own
            ? TypedResults.Ok(await mapping.ToDtoAsync(ctx, await joins.CurrentAsync(own, ct), ct))
            : ApiProblems.NotFound(NotFoundCode);
    }

    private static async Task<Results<Ok<PipelineJoinStationsDto>, UnauthorizedHttpResult, ProblemHttpResult>> StationsAsync(
        Guid id,
        string? side,
        SilexGisDbContext db,
        PipelineJoinRights rights,
        IAccessContextAccessor accessAccessor,
        HttpContext http,
        CancellationToken ct,
        string? q = null,
        long? after = null)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!RouteEnums.TryParse<PipelineJoinSide>(side, out var wanted))
        {
            return RouteEnums.Invalid<PipelineJoinSide>("side");
        }

        if (!Joins.IsRead(own.Join))
        {
            return ApiProblems.Conflict(NotReadyCode, "The two surveys have not been read yet.");
        }

        var rows = db.PipelineJoinStations.AsNoTracking().Where(s => s.JoinId == id && s.Side == wanted);
        var typed = q?.Trim();
        if (!string.IsNullOrEmpty(typed))
        {
            var pattern = LikePatterns.Containing(typed.Length > MaxSearchLength ? typed[..MaxSearchLength] : typed);
            rows = rows.Where(s => EF.Functions.ILike(s.Name, pattern, LikePatterns.Escape) || EF.Functions.ILike(s.Path, pattern, LikePatterns.Escape));
        }

        var total = await rows.CountAsync(ct);
        var page = await rows.Where(s => after == null || s.Id > after).OrderBy(s => s.Id).Take(StationsPerPage + 1).ToListAsync(ct);
        var more = page.Count > StationsPerPage;
        http.Response.Headers.CacheControl = NoStore;
        return TypedResults.Ok(new PipelineJoinStationsDto(
            [.. page.Take(StationsPerPage).Select(PipelineJoinMapping.ToDto)], more ? page[StationsPerPage - 1].Id : null, total));
    }

    private static async Task<Results<Ok<List<PipelineJoinPlaceDto>>, UnauthorizedHttpResult, ProblemHttpResult>> PlacesAsync(
        Guid id, PipelineJoinRights rights, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        return Joins.IsRead(own.Join)
            ? TypedResults.Ok((JoinSummary.Parse(own.Join.Summary).Places ?? []).Select(p => new PipelineJoinPlaceDto(p.File, p.Survey, p.Reason, p.Chosen)).ToList())
            : ApiProblems.Conflict(NotReadyCode, "The two surveys have not been read yet.");
    }

    private static async Task<Results<Ok<PipelineJoinDto>, UnauthorizedHttpResult, ProblemHttpResult>> ChangeAsync(
        Guid id,
        ChangePipelineJoinRequest request,
        PipelineJoinRights rights,
        Joins joins,
        PipelineJoinMapping mapping,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        return await AnswerAsync(ctx, id, await joins.ChangeAsync(id, request.Revision, request.Request, ct), rights, mapping, ct);
    }

    private static async Task<Results<Ok<PipelineJoinDto>, UnauthorizedHttpResult, ProblemHttpResult>> RefreshAsync(
        Guid id,
        RefreshPipelineJoinRequest request,
        PipelineJoinRights rights,
        Joins joins,
        PipelineJoinMapping mapping,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        return await rights.OwnAsync(ctx, id, ct) is not null
            ? await AnswerAsync(ctx, id, await joins.RefreshAsync(id, request.TargetId, ct), rights, mapping, ct)
            : ApiProblems.NotFound(NotFoundCode);
    }

    private static async Task<Results<Ok<PipelineJoinDiffDto>, UnauthorizedHttpResult, ProblemHttpResult>> DiffAsync(
        Guid id, PipelineJoinRights rights, Joins joins, PipelineJoinDownloads downloads, IAccessContextAccessor accessAccessor, HttpContext http, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        own = await joins.CurrentAsync(own, ct);
        if (NoChanges(own) is { } problem)
        {
            return problem;
        }

        await using var set = await downloads.OpenAsync(own.Join, ct);
        if (set is null)
        {
            return CannotTry(NotCheckedCode);
        }

        var (text, truncated) = await PipelineJoinDownloads.PatchAsync(set, ct);
        http.Response.Headers.CacheControl = NoStore;
        return TypedResults.Ok(new PipelineJoinDiffDto(text, truncated));
    }

    private static async Task<Results<Accepted<PipelineJoinTrialStartedDto>, UnauthorizedHttpResult, ProblemHttpResult>> TryAsync(
        Guid id,
        SilexGisDbContext db,
        PipelineJoinRights rights,
        Joins joins,
        PipelineJoinMapping mapping,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        own = await joins.CurrentAsync(own, ct);
        if (await mapping.CannotTryAsync(own, ct) is { } code)
        {
            return CannotTry(code);
        }

        var project = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == own.Project.Id, ct);
        if (project is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var trial = PipelineBuilds.Queue(db, project, PipelineTrigger.Manual, own.Join.BaseSha, ctx.UserId, clock, join: own.Join);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
        {
            return CannotTry(BusyCode);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsGoneMeanwhile(e))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        return TypedResults.Accepted($"/api/v1/pipeline-runs/{trial.Id}", new PipelineJoinTrialStartedDto(trial.Id));
    }

    private static async Task<Results<Ok<PipelineJoinComparisonDto>, UnauthorizedHttpResult, ProblemHttpResult>> ComparisonAsync(
        Guid id, PipelineJoinRights rights, PipelineJoinBuilds builds, PipelineJoinMeasures measures, IAccessContextAccessor accessAccessor, HttpContext http, CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var trial = await builds.TrialAsync(ctx, own.Project, own.Join, ct);
        var before = await builds.BeforeAsync(ctx, own.Project, own.Join, sameCommitOnly: true, ct);
        http.Response.Headers.CacheControl = NoStore;
        return TypedResults.Ok(new PipelineJoinComparisonDto(
            trial?.Id, trial?.Status, trial is not null && PipelineJoinBuilds.IsCurrent(own.Join, trial), before?.Id, own.Join.BaseSha,
            trial is { Status: PipelineStatus.Succeeded } ended ? await measures.CompareAsync(own.Join, before, ended, ct) : null));
    }

    private static async Task<Results<PushStreamHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> DownloadAsync(
        Guid id,
        SilexGisDbContext db,
        PipelineJoinRights rights,
        Joins joins,
        PipelineJoinDownloads downloads,
        PipelineJoinBuilds builds,
        PipelineJoinMeasures measures,
        IAccessContextAccessor accessAccessor,
        HttpContext http,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        if (await rights.OwnAsync(ctx, id, ct) is not { } own)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        own = await joins.CurrentAsync(own, ct);
        if (NoChanges(own) is { } problem)
        {
            return problem;
        }

        if (await downloads.OpenAsync(own.Join, ct) is not { } set)
        {
            return CannotTry(NotCheckedCode);
        }

        http.Response.RegisterForDisposeAsync(set);
        var trial = await builds.TrialAsync(ctx, own.Project, own.Join, ct) is { } latest && PipelineJoinBuilds.IsCurrent(own.Join, latest) ? latest : null;
        var language = await ReadingLanguage.ForAccountAsync(db, ctx.UserId, http.Request.Headers.AcceptLanguage, ct);
        var note = new JoinNote(
            language == "ro",
            own.Project.Name,
            own.Join.BaseRef.Replace("refs/heads/", string.Empty, StringComparison.Ordinal),
            own.Join.BaseSha!,
            trial?.Status,
            trial is { Status: PipelineStatus.Succeeded } ? await measures.SelectedAsync(own.Join, trial, ct) : null,
            JoinSummary.Parse(own.Join.Summary).Check?.PositionInFiles == true);

        // Who took a copy of the files, and nothing of what is in them.
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = ctx.UserId,
            Action = AuditActions.PipelineJoinDownloaded,
            EntityType = "pipelineJoin",
            EntityId = id.ToString(),
            RootEntityType = "pipelineProject",
            RootEntityId = own.Project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["act"] = "downloaded",
                ["commit"] = own.Join.BaseSha,
                ["positionInFiles"] = note.Position,
            }),
        });
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = NoStore;

        // The zip writer finishes each entry with synchronous writes even through its asynchronous
        // calls, which the web server refuses by default. Allowed for this one response.
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>() is { } control)
        {
            control.AllowSynchronousIO = true;
        }

        return TypedResults.Stream(
            target => PipelineJoinDownloads.WriteZipAsync(set, target, note, ct), "application/zip", PipelineJoinDownloads.NameOf(own.Join));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RemoveAsync(
        Guid id,
        SilexGisDbContext db,
        Joins joins,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        // Its maker may always take a join away, also one the rights for were lost since: removing it
        // tells nothing and only makes less of the survey stay behind.
        if (!await db.PipelineJoins.AnyAsync(j => j.Id == id && j.RequestedBy == ctx.UserId, ct))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        await joins.RemoveAsync(id, ctx.UserId, ct);
        return TypedResults.NoContent();
    }

    /// <summary>The answer to a change: the join as it is after it, or why it was not made.</summary>
    private static async Task<Results<Ok<PipelineJoinDto>, UnauthorizedHttpResult, ProblemHttpResult>> AnswerAsync(
        AccessContext ctx, Guid id, JoinChange change, PipelineJoinRights rights, PipelineJoinMapping mapping, CancellationToken ct) => change switch
        {
            JoinChange.OutOfDate => ApiProblems.Conflict(OutOfDateCode, "The join was changed meanwhile; load it again."),
            JoinChange.NotReady => ApiProblems.Conflict(NotReadyCode, "The two surveys have not been read yet."),
            JoinChange.TooSoon => ApiProblems.Conflict(TooSoonCode, "The branch was read less than a minute ago."),
            JoinChange.Made when await rights.OwnAsync(ctx, id, ct) is { } own => TypedResults.Ok(await mapping.ToDtoAsync(ctx, own, ct)),
            _ => ApiProblems.NotFound(NotFoundCode),
        };

    /// <summary>Why the join has no changed files of its present request for the repository as it is linked now; null when it has.</summary>
    private static ProblemHttpResult? NoChanges(OwnJoin own) =>
        !PipelineJoinBuilds.HasChanges(own.Join) ? CannotTry(PipelineJoinMapping.NoChangesCode(own.Join))
        : PipelineJoinMapping.RepositoryChanged(own.Join, own.Project) ? CannotTry(RepositoryChangedCode)
        : null;

    private static ProblemHttpResult CannotTry(string code) => ApiProblems.Conflict(code, code switch
    {
        StoppedCode => "Something the check found stands in the way of the join.",
        BusyCode => "A build of this repository has not finished yet.",
        TrialNeedsCompilerCode => "This installation cannot try a join; its files can be downloaded.",
        RepositoryChangedCode => "The repository or the branch of the link was changed; prepare the join again.",
        _ => "The present request has not been checked yet.",
    });

    private const string NoStore = "private, no-store";

    /// <summary>The most uploads offered for a repository.</summary>
    private const int MaxUploads = 200;
}

/// <summary>Not found while this installation does not build repositories, or does not offer joining.</summary>
internal sealed class PipelineJoinsEnabledFilter(IOptions<PipelineOptions> pipelines, IOptions<PipelineJoinOptions> joins) : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        PipelineJoinOptions.Offered(pipelines.Value, joins.Value)
            ? next(context)
            : ValueTask.FromResult<object?>(ApiProblems.NotFound(PipelineJoinEndpoints.DisabledCode));
}
