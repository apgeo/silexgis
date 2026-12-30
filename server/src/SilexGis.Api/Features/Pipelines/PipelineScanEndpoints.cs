// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The laser scans a linked repository's surveys are measured against, and how far each release's
/// survey is from them.
/// </summary>
/// <remarks>
/// <para>
/// A name gives nobody anything. Whoever may push writes the pipeline file, so a scan it names counts
/// only when it is one of a cave the link covers, and is told only to a caller who sees that cave's
/// survey models now — Read on the cave with its exact location open —, asked for each scan apart from
/// the floor of the link and the release. A name that is anything else has one answer: there is no
/// such scan. It does not say whether the scan was deleted, is another cave's, never was, or is not
/// the caller's to see. What a person called it is then told only to who may change the settings.
/// </para>
/// <para>
/// The figures name a station and say how far it is from rock, which is the survey's shape. They
/// decide nothing: no route that builds or publishes reads them.
/// </para>
/// </remarks>
internal static class PipelineScanEndpoints
{
    /// <summary>No such named scan, or no such scan, for this caller.</summary>
    public const string NotFoundCode = "pipeline_scan.not_found";

    /// <summary>The repository's settings name another scan so already.</summary>
    public const string NameTakenCode = "pipeline_scan.name_taken";

    /// <summary>The scan is named for that target already.</summary>
    public const string NamedAlreadyCode = "pipeline_scan.named_already";

    /// <summary>As many scans are named here as may be.</summary>
    public const string TooManyCode = "pipeline_scan.too_many";

    /// <summary>The repository has no target of that name, or none is known before its first build.</summary>
    public const string TargetUnknownCode = "pipeline_scan.target_unknown";

    /// <summary>The pipeline file names the scan, so it is taken out there.</summary>
    public const string FromFileCode = "pipeline_scan.from_file";

    internal static RouteGroupBuilder MapPipelineScanEndpoints(this RouteGroupBuilder api)
    {
        var link = api.MapGroup("/pipeline-projects/{projectId:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        link.MapGet("/scans", ListAsync)
            .WithName("listPipelineScans")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The laser scans a linked repository's surveys are measured against, by its pipeline file or by a person, and for who may change its settings the scans that can be added. A name that means no scan of the project's caves the caller sees is listed without one.");
        link.MapPost("/scans", AddAsync)
            .WithName("addPipelineScan")
            .WithValidation<PipelineScanRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Names a finished scan of one of the project's caves for the releases of one target to be measured against. Needs what changing the repository's settings needs. The next release is measured by itself; a standing one when somebody asks.");
        link.MapDelete("/scans/{id:guid}", RemoveAsync)
            .WithName("removePipelineScan")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Takes a scan a person named off the repository; one the pipeline file names is refused with 409 pipeline_scan.from_file. The scan itself is not touched.");
        link.MapGet("/releases/{number:int}/scans", OfReleaseAsync)
            .WithName("listPipelineReleaseScans")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("How far the surveys of a release are from the scans the repository names now, a line for each scan and target. The figures are given only for a scan the caller sees with its cave's exact location. They keep nothing from being published.");
        link.MapPost("/releases/{number:int}/scans/{scanModelId:guid}/comparison", CompareAsync)
            .WithName("comparePipelineReleaseScan")
            .WithValidation<PipelineReleaseScanQuery>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Has the survey of one target of a release measured against a scan, or measured again (Write on the scan's cave). The first time the scan is prepared by the worker, which can take minutes. Refused while the scan has no place, while its processing is queued or running for something else, and while a step of it is being done on another computer.");
        return api;
    }

    private static async Task<Results<Ok<PipelineScansDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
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
        return link.Problem is { } problem
            ? problem
            : TypedResults.Ok(await AnswerAsync(db, access, protection, ctx, link.Value!, link.Cave!, ct));
    }

    private static async Task<Results<Ok<PipelineScansDto>, UnauthorizedHttpResult, ProblemHttpResult>> AddAsync(
        Guid projectId,
        PipelineScanRequest request,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.Edit, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var project = link.Value!;
        if (!(await PipelineCaves.DefinitionTargetsAsync(db, projectId, ct)).Contains(request.TargetId!, StringComparer.Ordinal))
        {
            return ApiProblems.Conflict(
                TargetUnknownCode, "The repository has no target of this name. Its targets are known after its first build.");
        }

        if (!(await SeenAsync(db, access, protection, ctx, project, [request.CaveSurveyId], ct)).ContainsKey(request.CaveSurveyId))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PipelineStoreSql.LockProjectAsync(db, projectId, ct);
            var standing = await db.PipelineProjectScans.AsNoTracking().Where(s => s.PipelineProjectId == projectId).ToListAsync(ct);
            if (standing.Any(s => s.CaveSurveyId == request.CaveSurveyId && s.TargetId == request.TargetId))
            {
                return ApiProblems.Conflict(NamedAlreadyCode, "This scan is named for this target already.");
            }

            if (standing.Any(s => s.Name == request.Name))
            {
                return ApiProblems.Conflict(NameTakenCode, "Another scan of this repository has this name.");
            }

            if (standing.Count(s => !s.FromFile) >= ProjectScans.MaxLinked)
            {
                return ApiProblems.Conflict(TooManyCode, $"At most {ProjectScans.MaxLinked} scans can be named here.");
            }

            var row = new PipelineProjectScan
            {
                PipelineProjectId = projectId,
                Name = request.Name!,
                CaveSurveyId = request.CaveSurveyId,
                TargetId = request.TargetId!,
                WarnOver = request.WarnOver,
                LinkedBy = ctx.UserId,
            };
            db.PipelineProjectScans.Add(row);
            Audit(db, ctx.UserId, row, added: true);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return TypedResults.Ok(await AnswerAsync(db, access, protection, ctx, project, link.Cave!, ct));
    }

    private static async Task<Results<Ok<PipelineScansDto>, UnauthorizedHttpResult, ProblemHttpResult>> RemoveAsync(
        Guid projectId,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.Edit, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var row = await db.PipelineProjectScans.FirstOrDefaultAsync(s => s.Id == id && s.PipelineProjectId == projectId, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (row.FromFile)
        {
            return ApiProblems.Conflict(FromFileCode, "The repository's pipeline file names this scan. Take it out there.");
        }

        db.PipelineProjectScans.Remove(row);
        Audit(db, ctx.UserId, row, added: false);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await AnswerAsync(db, access, protection, ctx, link.Value!, link.Cave!, ct));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineReleaseScanDto>>, UnauthorizedHttpResult, ProblemHttpResult>> OfReleaseAsync(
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

        return TypedResults.Ok<IReadOnlyList<PipelineReleaseScanDto>>(
            [.. (await LinesAsync(db, access, protection, ctx, found.Value!, found.Cave!, ct)).Select(l => l.Answer)]);
    }

    private static async Task<Results<Accepted<PipelineReleaseScanDto>, UnauthorizedHttpResult, ProblemHttpResult>> CompareAsync(
        Guid projectId,
        int number,
        Guid scanModelId,
        [AsParameters] PipelineReleaseScanQuery query,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        ITypedPropertiesValidator schemas,
        ScanWorkerHandoff worker,
        TimeProvider clock,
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

        // The scan has to be one the link names for this target, and one the caller sees: whoever sees
        // a release could otherwise put its survey beside any scan whose id they have.
        var release = found.Value!;
        var target = query.Target!;
        var line = (await LinesAsync(db, access, protection, ctx, release, found.Cave!, ct))
            .FirstOrDefault(l => l.Scan?.Id == scanModelId && l.Answer.TargetId == target);
        if (line?.Scan is not { } scan)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!line.Answer.MayCompare)
        {
            return ApiProblems.Forbidden();
        }

        var (frame, obstacle) = ScanSurveyLines.FrameOfRelease(scan, await ScanSurveyLines.FitOfAsync(db, scan, ct));
        if (frame is null)
        {
            return ApiProblems.Conflict(ScanComparisonHandler.RefusalOf(obstacle), obstacle switch
            {
                ScanSurveyObstacle.NotPlaced => "The scan has not been placed, so nothing says where the survey lies in it.",
                ScanSurveyObstacle.HeightsRelative =>
                    "The scan was placed on a survey whose heights count from a zero of their own, so nothing says how high another survey lies in it.",
                _ => "The scan has not been tiled yet, so it has no frame to compare a survey in.",
            });
        }

        var surveyHash = ScanComparisons.ReleaseHash(release.Id, target);
        var asked = await ScanComparisonRequests.AskAsync(
            db,
            scan,
            c => c.PipelineReleaseId == release.Id && c.TargetId == target,
            row => (row.PipelineReleaseId, row.TargetId) = (release.Id, target),
            outline => ScanComparisons.InputsHash(frame, surveyHash, outline),
            ctx.UserId,
            schemas,
            worker,
            clock,
            ct);
        if (asked.Problem is { } refused)
        {
            return refused;
        }

        return asked.Row is null
            ? ApiProblems.NotFound(NotFoundCode)
            : TypedResults.Accepted(
                $"/api/v1/pipeline-projects/{projectId}/releases/{number}/scans",
                (await LinesAsync(db, access, protection, ctx, release, found.Cave!, ct))
                    .Where(l => l.Scan?.Id == scanModelId && l.Answer.TargetId == target)
                    .Select(l => l.Answer)
                    .FirstOrDefault() ?? line.Answer);
    }

    private static async Task<PipelineScansDto> AnswerAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, Feature cave, CancellationToken ct)
    {
        var named = await ProjectScans.NamedAsync(db, project.Id, ct);
        var mayEdit = (await PipelineAccess.RightsAsync(db, access, ctx, project, cave, ct)).Edit;
        var seen = await SeenAsync(db, access, protection, ctx, project, mayEdit ? null : [.. named.Select(n => n.CaveSurveyId).Distinct()], ct);
        return new PipelineScansDto(
            [
                .. named.Select(n => new PipelineScanDto(
                    n.Id, NameFor(n, seen.ContainsKey(n.CaveSurveyId), mayEdit), n.TargetId, n.WarnOver, n.FromFile, seen.GetValueOrDefault(n.CaveSurveyId)?.Source)),
            ],
            mayEdit,
            mayEdit
                ? [.. seen.Values.Select(s => s.Source).OrderBy(s => s.CaveName, StringComparer.CurrentCulture).ThenBy(s => s.Title, StringComparer.CurrentCulture)]
                : [],
            mayEdit ? await PipelineCaves.DefinitionTargetsAsync(db, project.Id, ct) : [],
            PipelineScan.MostWarnOverM);
    }

    /// <summary>
    /// What a caller is told a scan is called. The file's names are read in the file; one a person typed
    /// may say what the scan is of, so it goes with the scan, or with the right to change it here.
    /// </summary>
    private static string? NameFor(PipelineProjectScan scan, bool seen, bool mayEdit) =>
        scan.FromFile || seen || mayEdit ? scan.Name : null;

    /// <summary>A scan the caller sees, and what they are told of it.</summary>
    private sealed record SeenScan(SurveyModel Newest, Feature Cave, PipelineScanSourceDto Source);

    /// <summary>
    /// Of <paramref name="surveyIds"/> — every scan there is when null —, those that are finished scans
    /// of a cave the link covers now and whose cave's survey models the caller sees now. The one place
    /// that says a named scan is one; whatever it leaves out is not told apart.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, SeenScan>> SeenAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, IReadOnlyCollection<Guid>? surveyIds, CancellationToken ct)
    {
        if (surveyIds is { Count: 0 })
        {
            return new Dictionary<Guid, SeenScan>();
        }

        var covered = await PipelineCaves.CoveredAsync(db, project, ct);
        var scans = surveyIds is null
            ? await ProjectScans.OfCavesAsync(db, covered, ct)
            : await ProjectScans.NewestAsync(db, covered, surveyIds, ct);
        var caveIds = scans.Values.Select(s => s.CaveFeatureId).Distinct().ToList();
        var caves = await db.Features.AsNoTracking().Where(f => caveIds.Contains(f.Id)).ToListAsync(ct);
        var open = new Dictionary<Guid, Feature>();
        foreach (var cave in caves)
        {
            if (await SurveyModelAccess.VisibleAsync(access, protection, ctx, cave, ct))
            {
                open[cave.Id] = cave;
            }
        }

        var ids = scans.Keys.ToList();
        var titles = await db.CaveSurveys.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Title, ct);
        return scans
            .Where(s => open.ContainsKey(s.Value.CaveFeatureId))
            .ToDictionary(s => s.Key, s =>
            {
                var (model, cave) = (s.Value, open[s.Value.CaveFeatureId]);
                return new SeenScan(model, cave, new PipelineScanSourceDto(
                    cave.Id, cave.Name ?? string.Empty, s.Key, model.Id, titles.GetValueOrDefault(s.Key) ?? model.Name, model.SurveyedAt, model.CreatedAt));
            });
    }

    /// <summary>A line of a release's scans with the scan it is of.</summary>
    private sealed record ReleaseLine(SurveyModel? Scan, PipelineReleaseScanDto Answer);

    /// <summary>
    /// What a caller who opens <paramref name="release"/> is told of its scans: a line for each scan
    /// the link names now for a target the release has.
    /// </summary>
    private static async Task<IReadOnlyList<ReleaseLine>> LinesAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineRelease release, Feature cave, CancellationToken ct)
    {
        var targets = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id).Select(o => o.TargetId).Distinct().ToListAsync(ct);
        var named = (await ProjectScans.NamedAsync(db, release.PipelineProjectId, ct)).Where(n => targets.Contains(n.TargetId)).ToList();
        if (named.Count == 0)
        {
            return [];
        }

        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == release.PipelineProjectId, ct);
        var seen = await SeenAsync(db, access, protection, ctx, project, [.. named.Select(n => n.CaveSurveyId).Distinct()], ct);

        var mayEdit = named.Any(n => !seen.ContainsKey(n.CaveSurveyId))
            && (await PipelineAccess.RightsAsync(db, access, ctx, project, cave, ct)).Edit;

        // Of the scan's newest version, or failing that of an earlier one of the same scan, which is
        // then said to be out of date.
        var surveyIds = seen.Keys.ToList();
        var rows = await (
            from comparison in db.ScanComparisons.AsNoTracking()
            join model in db.SurveyModels.AsNoTracking() on comparison.ScanModelId equals model.Id
            where comparison.PipelineReleaseId == release.Id && model.CaveSurveyId != null && surveyIds.Contains(model.CaveSurveyId.Value)
            orderby model.CreatedAt descending, model.Id descending
            select new
            {
                SurveyId = model.CaveSurveyId!.Value,
                model.CaveFeatureId,
                Comparison = new ScanComparisonRow
                {
                    ScanModelId = comparison.ScanModelId,
                    TargetId = comparison.TargetId,
                    Status = comparison.Status,
                    ErrorCode = comparison.ErrorCode,
                    Figures = comparison.Figures,
                    OutlineArtifactId = comparison.OutlineArtifactId,
                    PlacementHash = comparison.PlacementHash,
                    FinishedAt = comparison.FinishedAt,
                },
            }).ToListAsync(ct);
        var lines = new List<ReleaseLine>();
        var written = new Dictionary<Guid, ScanNow>();
        foreach (var name in named)
        {
            if (seen.GetValueOrDefault(name.CaveSurveyId) is not { } scan)
            {
                lines.Add(new ReleaseLine(null, new PipelineReleaseScanDto(
                    NameFor(name, seen: false, mayEdit), name.TargetId, name.WarnOver, name.FromFile, null, null, null, null, PipelineScanAge.Current, false, false, null)));
                continue;
            }

            if (!written.TryGetValue(scan.Newest.Id, out var now))
            {
                now = new ScanNow(
                    (await ScanComparisons.OutlineAsync(db, scan.Newest, ct))?.Id,
                    PlacementOf(ScanSurveyLines.FrameOfRelease(scan.Newest, null).Frame),
                    PlacementOf(ScanSurveyLines.FrameOfRelease(scan.Newest, await ScanSurveyLines.FitOfAsync(db, scan.Newest, ct)).Frame),
                    await SurveyModelAccess.WritableAsync(access, ctx, scan.Cave, ct));
                written[scan.Newest.Id] = now;
            }

            // The cave is asked of the row as well: a survey moved to another cave took its versions with it.
            var row = rows.FirstOrDefault(r => r.SurveyId == name.CaveSurveyId && r.Comparison.TargetId == name.TargetId && r.CaveFeatureId == scan.Cave.Id)?.Comparison;
            var figures = row?.Figures is { } json ? JsonSerializer.Deserialize<ScanComparisonFigures>(json, JsonSerializerOptions.Web) : null;
            lines.Add(new ReleaseLine(scan.Newest, new PipelineReleaseScanDto(
                name.Name,
                name.TargetId,
                name.WarnOver,
                name.FromFile,
                scan.Source,
                row?.Status,
                row?.ErrorCode,
                figures is null ? null : Of(figures),
                row is null ? PipelineScanAge.Current : AgeOf(row, scan.Newest.Id, now),
                figures?.NineOfTenM is { } far && name.WarnOver is { } most && far > most,
                now.Writable,
                row?.FinishedAt)));
        }

        return lines;
    }

    /// <summary>What a comparison made now would be of.</summary>
    /// <param name="Outline">What the scan is reduced to; null while it is not prepared.</param>
    /// <param name="Placement">Where it stands; null when nowhere.</param>
    /// <param name="PlacementToMeasureFrom">The same, and null as well when its heights are of no use for a built survey.</param>
    /// <param name="Writable">The caller may have it compared.</param>
    private sealed record ScanNow(Guid? Outline, string? Placement, string? PlacementToMeasureFrom, bool Writable);

    /// <summary>
    /// What was done with the scan since a comparison's answer. A refusal has an age as a figure has:
    /// one because the scan had no place is of no use once it has one. One of the survey itself has
    /// none, since nothing done with the scan mends it.
    /// </summary>
    private static PipelineScanAge AgeOf(ScanComparisonRow row, Guid newest, ScanNow now)
    {
        if (row.Figures is null
            && (row.Status != ScanComparisonStatus.Refused || ScanComparisonRefusals.IsOfTheSurvey(row.ErrorCode)))
        {
            return PipelineScanAge.Current;
        }

        if (row.ScanModelId != newest)
        {
            return PipelineScanAge.ScanReplaced;
        }

        if (row.Figures is not null)
        {
            return row.OutlineArtifactId != now.Outline ? PipelineScanAge.ScanReplaced
                : now.Placement is null || row.PlacementHash != now.Placement ? PipelineScanAge.ScanMoved
                : PipelineScanAge.Current;
        }

        if (row.ErrorCode is ScanComparisonRefusals.OutlineMissing or ScanComparisonRefusals.OutlineInvalid)
        {
            return now.Outline is null ? PipelineScanAge.Current : PipelineScanAge.ScanReplaced;
        }

        return row.PlacementHash != now.PlacementToMeasureFrom ? PipelineScanAge.ScanMoved : PipelineScanAge.Current;
    }

    private static string? PlacementOf(ScanSurveyFrame? frame) => frame is null ? null : ScanComparisons.PlacementHash(frame);

    private static PipelineScanFiguresDto Of(ScanComparisonFigures figures) => new(
        figures.CellM,
        figures.Stations,
        figures.Covered,
        figures.NineOfTenM,
        figures.WorstM,
        figures.WorstStation,
        figures.Legs,
        figures.LegsThrough,
        figures.PlacedOn ?? figures.Fitted.Count,
        figures.Fitted.Count,
        figures.HeightShiftM);

    /// <summary>The link's own row is kept out of the change history, so what a person names is written there by hand.</summary>
    private static void Audit(SilexGisDbContext db, Guid by, PipelineProjectScan scan, bool added)
    {
        var said = new Dictionary<string, object?>
        {
            ["name"] = scan.Name, ["scan"] = scan.CaveSurveyId.ToString(), ["target"] = scan.TargetId, ["warnOver"] = scan.WarnOver,
        };
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = by,
            Action = AuditActions.Updated,
            EntityType = PipelineOwnership.AuditEntityType,
            EntityId = scan.PipelineProjectId.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["comparedScan"] = new Dictionary<string, object?> { ["old"] = added ? null : said, ["new"] = added ? said : null },
            }),
        });
    }
}
