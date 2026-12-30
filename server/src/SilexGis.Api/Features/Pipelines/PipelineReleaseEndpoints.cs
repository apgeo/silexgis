// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A link's releases: the list, one release with its manifest, a release's file, "latest" — what
/// is published of one output of one target — the comparison of two releases, and the link's
/// targets with what is Live for each.
/// </summary>
/// <remarks>
/// <para>
/// Every route asks what seeing the link asks (<see cref="PipelineAccess"/>), and a release's file
/// also the floor on every cave written on the release itself
/// (<see cref="PipelineArtefactAccess.SeeReleaseOutputAsync"/>): a release's files are a build's
/// files, the cave's survey at its exact position.
/// </para>
/// <para>
/// "Latest" is answered per target and per output, never from the link's one stage row: a
/// publication may cover some targets and withhold some outputs, and the stage then names a release
/// some of whose files nobody published. Files are handed over as a build's are — bytes to be
/// saved, never shown, never cached, tagged by their hash so a client holding it is answered 304.
/// </para>
/// </remarks>
internal static class PipelineReleaseEndpoints
{
    /// <summary>The release a "latest" or a release's file comes from, by its number.</summary>
    public const string ReleaseHeader = "X-SilexGIS-Release";

    /// <summary>The commit that release was built from.</summary>
    public const string CommitHeader = "X-SilexGIS-Commit";

    /// <summary>The publication that published it; absent for a preview and for a release's own file.</summary>
    public const string PublicationHeader = "X-SilexGIS-Publication";

    private const string FileCacheControl = "private, no-store";

    internal static RouteGroupBuilder MapPipelineReleaseEndpoints(this RouteGroupBuilder api)
    {
        var link = api.MapGroup("/pipeline-projects/{projectId:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        link.MapGet("/releases", ListAsync)
            .WithName("listPipelineReleases")
            .WithValidation<PipelineReleasePageQuery>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A page of the releases a linked repository's builds recorded, newest first, with the targets each is Live for and whether its files are still there.");
        link.MapGet("/releases/{number:int}", ReleaseAsync)
            .WithName("getPipelineRelease")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One release, with every output's file name, size and hash, what publishing it does, and the publications that published it.");
        link.MapGet("/releases/{number:int}/outputs/{outputId}", ReleaseFileAsync)
            .WithName("downloadPipelineReleaseOutput")
            .WithValidation<PipelineReleaseFileQuery>()
            .Produces(StatusCodes.Status200OK, contentType: PipelineRunEndpoints.ArtefactContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One output's file of a release, always as an attachment of bytes. The target is needed when more than one target has that output.");
        link.MapGet("/latest/{outputId}", LatestAsync)
            .WithName("downloadPipelineLatest")
            .WithValidation<PipelineLatestQuery>()
            .Produces(StatusCodes.Status200OK, contentType: PipelineRunEndpoints.ArtefactContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("What is published of one output of one target: the file its publication last wrote, with the release, commit and publication in headers. With stage=preview, the newest release's file instead; with the name of one of the repository's stages, the file of the release on it.");
        link.MapGet("/releases/{number:int}/compare", CompareAsync)
            .WithName("comparePipelineReleases")
            .WithValidation<PipelineReleaseCompareQuery>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Two releases of a link side by side: each output equal, different or only in one, by hash, and each target's figures with their differences.");
        link.MapGet("/targets", TargetsAsync)
            .WithName("listPipelineTargets")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A linked repository's targets, each with the cave it publishes to and the release and publication that are Live for it.");
        return api.MapPipelineSlotEndpoints().MapPipelineTargetEndpoints().MapPipelineStageEndpoints().MapPipelineScanEndpoints();
    }

    private static async Task<Results<Ok<PagedResult<PipelineReleaseSummaryDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid projectId,
        [AsParameters] PipelineReleasePageQuery query,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        // A release of a cave the caller may not place is left out, as its page would be not found.
        var all = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId)
            .OrderByDescending(r => r.Number)
            .ToListAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, link.Value!, ct);
        var open = await floor.OpenAsync(all, release => release.CoveredCaves, ct);

        var rights = await PipelineAccess.RightsAsync(db, access, ctx, link.Value!, link.Cave!, ct);
        var (page, pageSize) = Paging.Normalize(query.Page, query.PageSize);
        var shown = open.Skip(Paging.Offset(page, pageSize)).Take(pageSize).ToList();
        return TypedResults.Ok(new PagedResult<PipelineReleaseSummaryDto>(
            await PipelineReleaseMapping.SummariesAsync(db, projectId, shown, floor, rights, ct), page, pageSize, open.Count));
    }

    private static async Task<Results<Ok<PipelineReleaseDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReleaseAsync(
        Guid projectId,
        int number,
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

        var found = await PipelineArtefactAccess.SeeReleaseAsync(db, access, protection, ctx, projectId, number, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        var rights = await PipelineAccess.RightsAsync(db, access, ctx, project, found.Cave!, ct);
        return TypedResults.Ok(await PipelineReleaseMapping.ToDtoAsync(db, found.Value!, floor, rights, ct));
    }

    private static async Task<Results<FileStreamHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> ReleaseFileAsync(
        Guid projectId,
        int number,
        string outputId,
        [AsParameters] PipelineReleaseFileQuery query,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineArtefactStore store,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineArtefactAccess.SeeReleaseAsync(db, access, protection, ctx, projectId, number, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var release = found.Value!;
        var targets = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.OutputId == outputId)
            .Select(o => o.TargetId).Distinct().OrderBy(t => t).ToListAsync(ct);
        if (TargetOf(query.Target, targets) is not { } target)
        {
            return Refusal(query.Target, targets);
        }

        var file = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.TargetId == target && o.OutputId == outputId)
            .OrderBy(o => o.Part)
            .FirstOrDefaultAsync(ct);
        return file is null
            ? ApiProblems.NotFound(PublishCodes.LatestOutputUnknown)
            : await ServeAsync(http, db, store, new PublishedFile(release, file, null), ct);
    }

    private static async Task<Results<FileStreamHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> LatestAsync(
        Guid projectId,
        string outputId,
        [AsParameters] PipelineLatestQuery query,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineArtefactStore store,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var targets = await PipelineReleases.TargetsWithOutputAsync(db, projectId, outputId, ct);
        if (TargetOf(query.Target, targets) is not { } target)
        {
            return Refusal(query.Target, targets);
        }

        var published = query.Stage switch
        {
            null => await PipelineReleases.PublishedFileAsync(db, projectId, target, outputId, ct),
            PipelineLatestQuery.Preview => await PipelineReleases.NewestFileAsync(db, projectId, target, outputId, ct),
            _ => await PipelineReleases.StageFileAsync(db, projectId, query.Stage, target, outputId, ct),
        };
        if (published is null
            || !await PipelineArtefactAccess.SeeReleaseOutputAsync(db, access, protection, ctx, link.Value!, published.Release, ct))
        {
            return ApiProblems.NotFound(PublishCodes.LatestNotPublished);
        }

        return await ServeAsync(http, db, store, published, ct);
    }

    private static async Task<Results<Ok<PipelineReleaseComparisonDto>, UnauthorizedHttpResult, ProblemHttpResult>> CompareAsync(
        Guid projectId,
        int number,
        [AsParameters] PipelineReleaseCompareQuery query,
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

        var here = await PipelineArtefactAccess.SeeReleaseAsync(db, access, protection, ctx, projectId, number, ct);
        if (here.Problem is { } problem)
        {
            return problem;
        }

        var there = await PipelineArtefactAccess.SeeReleaseAsync(db, access, protection, ctx, projectId, query.With!.Value, ct);
        return there.Problem is { } other
            ? other
            : TypedResults.Ok(await PipelineReleaseMapping.CompareAsync(db, here.Value!, there.Value!, ct));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineTargetDto>>, UnauthorizedHttpResult, ProblemHttpResult>> TargetsAsync(
        Guid projectId,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, link.Value!, ct);
        var live = await floor.LiveAsync(projectId, ct);
        return TypedResults.Ok(await PipelineReleaseMapping.TargetsAsync(db, projectId, link.Cave!, live, ct));
    }

    /// <summary>
    /// The target a file is asked of: the one named, when it has the output; the only one that has it
    /// when none is named. Null when the request must be refused (<see cref="Refusal"/>).
    /// </summary>
    private static string? TargetOf(string? asked, IReadOnlyList<string> targets) =>
        asked is not null
            ? targets.Contains(asked, StringComparer.Ordinal) ? asked : null
            : targets.Count == 1 ? targets[0] : null;

    /// <summary>
    /// Why no target could be chosen: no release has that output (or not for the target named), or
    /// more than one target has it and none was named — then the targets' ids are given.
    /// </summary>
    private static ProblemHttpResult Refusal(string? asked, IReadOnlyList<string> targets) =>
        asked is null && targets.Count > 1
            ? ApiProblems.BadRequest(
                PublishCodes.LatestTargetRequired, "More than one target has that output: name the target.", "targets", targets)
            : ApiProblems.NotFound(PublishCodes.LatestOutputUnknown);

    /// <summary>
    /// A release's file as a build's file is handed over, with the release, its commit and the
    /// publication in headers — or not found when its release no longer has its files: a file is
    /// served only while some build still names it by its hash.
    /// </summary>
    /// <param name="namesCommit">Whether the commit is named: not to the public, which is told release and publication numbers only.</param>
    /// <param name="notFoundCode">The code a file that is no longer there is answered with.</param>
    /// <param name="cacheControl">What the answer tells caches.</param>
    internal static async Task<Results<FileStreamHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> ServeAsync(
        HttpContext http,
        SilexGisDbContext db,
        PipelineArtefactStore store,
        PublishedFile published,
        CancellationToken ct,
        bool namesCommit = true,
        string notFoundCode = PublishCodes.ReleaseFilesGone,
        string cacheControl = FileCacheControl)
    {
        var file = published.File;
        if (!(await PipelineReleasesSql.FilesAvailableAsync(db, [published.Release.Id], ct)).Contains(published.Release.Id)
            || Open(store, file) is not { } content)
        {
            return ApiProblems.NotFound(notFoundCode);
        }

        http.Response.Headers[ReleaseHeader] = published.Release.Number.ToString(CultureInfo.InvariantCulture);
        if (namesCommit)
        {
            http.Response.Headers[CommitHeader] = published.Release.CommitSha;
        }

        if (published.PublicationNumber is { } publication)
        {
            http.Response.Headers[PublicationHeader] = publication.ToString(CultureInfo.InvariantCulture);
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = cacheControl;
        return TypedResults.Stream(
            content,
            PipelineRunEndpoints.ArtefactContentType,
            fileDownloadName: PipelineRunEndpoints.FileNameOf(file.Path),
            entityTag: new EntityTagHeaderValue($"\"{file.Sha256}\""),
            enableRangeProcessing: true);
    }

    /// <summary>The stored file a manifest row names, whole, or null when it is not there as the row says.</summary>
    internal static Stream? Open(PipelineArtefactStore store, PipelineReleaseOutput file)
    {
        if (!PipelineArtefactStore.IsBlobName(file.Sha256))
        {
            return null;
        }

        Stream content;
        try
        {
            content = store.OpenRead(file.Sha256);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        if (content.Length != file.SizeBytes)
        {
            content.Dispose();
            return null;
        }

        return content;
    }
}
