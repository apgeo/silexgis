// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.SurveyUploads;

/// <summary>
/// Surveys sent from a field device: open an upload, send its files one by one, say it is
/// complete, and watch its processing run.
/// </summary>
/// <remarks>
/// <para>
/// Every file is archived the moment it arrives — as a survey source of the cave, or as a
/// document attached to it — inside the upload's upload batch, before anything reads it. A
/// processing run reads copies, so nothing it does can change what was archived, and a device
/// that loses its signal halfway has lost nothing it already sent.
/// </para>
/// <para>
/// Every route here answers on the cave's survey terms: Read on the cave <b>and</b> its exact
/// location open to the caller, because a survey archive carries fixed stations, a Therion source
/// carries fix lines, and the processing run's messages and log quote both. A caller who fails
/// either half is told the upload does not exist, never that it is not for them. Changing an
/// upload — opening one, sending a file, completing, abandoning, running again — needs Write on
/// the cave as well.
/// </para>
/// <para>
/// These are the routes a personal access key made for survey uploads opens, so a device is
/// given a key rather than the account's password.
/// </para>
/// </remarks>
public static partial class SurveyUploadEndpoints
{
    /// <summary>The version of this exchange the server serves.</summary>
    public const int ContractVersion = 1;

    /// <summary>The header a device names the contract version it speaks in.</summary>
    public const string ContractHeader = "X-SilexGis-Contract";

    /// <summary>How often a device is told to ask how its upload is getting on.</summary>
    public const int PollIntervalSeconds = 3;

    /// <summary>The survey tools accepted, by the names an upload's <c>source</c> uses.</summary>
    public static readonly IReadOnlyList<string> Sources = ["topodroid", "pointcloud", "mandeye"];

    /// <summary>The origin an upload's <c>source</c> names, or null for a name not accepted.</summary>
    public static SurveyOrigin? OriginOf(string? source) => source?.Trim().ToLowerInvariant() switch
    {
        "topodroid" => SurveyOrigin.TopoDroid,
        "pointcloud" => SurveyOrigin.PointCloud,
        "mandeye" => SurveyOrigin.Mandeye,
        _ => null,
    };

    public const string ContractUnsupportedCode = "survey_upload.contract_unsupported";
    public const string SourceUnsupportedCode = "survey_upload.source_unsupported";
    public const string CaveRequiredCode = "survey_upload.cave_required";
    public const string CaveAmbiguousCode = "survey_upload.cave_ambiguous";
    public const string CaveNotFoundCode = "cave.not_found";
    public const string CaveCreationDisabledCode = "survey_upload.cave_creation_disabled";
    public const string CaveTypeUnknownCode = "survey_upload.cave_type_unknown";
    public const string SurveyNotFoundCode = "survey_upload.survey_not_found";
    public const string OutputUnknownCode = "survey_upload.output_unknown";
    public const string BusyCode = "survey_upload.busy";
    public const string NotFoundCode = "survey_upload.not_found";
    public const string NotReceivingCode = "survey_upload.not_receiving";
    public const string ExpiredCode = "survey_upload.expired";
    public const string FilesMissingCode = "survey_upload.files_missing";
    public const string NotCompletedCode = "survey_upload.not_completed";
    public const string RunInProgressCode = "survey_upload.run_in_progress";

    /// <summary>The version is a repository's build, which is run again by building the repository, not by its version alone.</summary>
    public const string RerunNotOfferedCode = "survey_upload.rerun_not_offered";

    /// <summary>The choice of how much of a point cloud to show does not satisfy the thinning step's parameters.</summary>
    public const string DisplayInvalidCode = "survey_upload.display_invalid";

    /// <summary>A step named as done on another computer is not one the upload's recipe runs on a worker.</summary>
    public const string ExternalStepInvalidCode = "survey_upload.external_step_invalid";

    /// <summary>A refined session was sent without naming, or for a survey that is not, a recording processed here.</summary>
    public const string SessionNeedsScanCode = "survey_upload.session_needs_scan";

    /// <summary>The page size a listing uses when it names none, and the most it may ask for.</summary>
    public const int DefaultPageSize = 50;

    public const int MaxPageSize = 100;

    public static RouteGroupBuilder MapSurveyUploadEndpoints(this RouteGroupBuilder api)
    {
        // Metadata is fixed when the route is mapped, so the per-file cap that keeps the web server
        // from cutting a large survey archive off before the handler runs is read here. The route
        // takes survey archives and point clouds alike, so its cap is the larger of the two; each
        // upload's own cap is checked when it is opened and again as its bytes arrive.
        var services = ((IEndpointRouteBuilder)api).ServiceProvider;
        var fileCap = Math.Max(
            services.GetRequiredService<IOptions<SurveyUploadOptions>>().Value.FileCap,
            services.GetRequiredService<IOptions<ScanOptions>>().Value.UploadCap);

        var uploads = api.MapGroup("/survey-uploads")
            .WithTags("SurveyUploads")
            .AcceptsAccessKey(AccessKeyPurpose.SurveyUpload);

        // Read before anything else, so it never refuses a contract version — it is where a
        // device learns which one the server speaks.
        uploads.MapGet("/capabilities", CapabilitiesAsync)
            .WithName("surveyUploadCapabilities")
            .WithSummary("What this server takes from a survey tool: sizes, file kinds, the compiler, cave creation, outputs.");

        uploads.MapGet("/", ListAsync)
            .WithName("listSurveyUploads")
            .AddEndpointFilter<ContractFilter>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Uploads of caves whose survey the caller may see with the exact location, newest first.");
        uploads.MapPost("/", OpenAsync)
            .WithName("openSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .WithValidation<SurveyUploadOpenRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status426UpgradeRequired)
            .WithSummary("Opens an upload of one survey: where it goes (a cave, a survey, a new cave, or one made from the title) and every file that will be sent.");
        uploads.MapGet("/{id:guid}", GetAsync)
            .WithName("getSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("An upload and how its processing is getting on.");
        uploads.MapPut("/{id:guid}/files/{name}", PutFileAsync)
            .WithName("putSurveyUploadFile")
            .AddEndpointFilter<ContractFilter>()
            .DisableAntiforgery()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(fileCap))
            .Accepts<Stream>("application/octet-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .WithSummary("Sends one declared file as the raw request body; archives it at once. A repeat for a file already archived answers what the first did.");
        uploads.MapPost("/{id:guid}/complete", CompleteAsync)
            .WithName("completeSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .WithSummary("Says every file has been sent, and queues the processing run.");
        uploads.MapPost("/{id:guid}/rerun", RerunAsync)
            .WithName("rerunSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .WithValidation<SurveyUploadRerunRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Runs a finished upload's processing again on its archived files, with its options or new ones.");
        uploads.MapDelete("/{id:guid}", AbandonAsync)
            .WithName("abandonSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Abandons an upload still receiving files. The files already sent stay archived.");

        MapExternalStepEndpoints(uploads, fileCap);
        MapSurfaceEndpoints(uploads);
        MapStopEndpoint(uploads);
        MapPublicLinkEndpoints(api);
        MapViewerEndpoints(api);
        return api;
    }

    private static async Task<Results<Ok<SurveyUploadCapabilitiesDto>, UnauthorizedHttpResult>> CapabilitiesAsync(
        SilexGisDbContext db,
        IOptions<SurveyUploadOptions> options,
        IOptions<ScanOptions> scans,
        ISurveyCompiler compiler,
        IAccessContextAccessor accessAccessor,
        SurveyUploadPublicLinkService links,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // The account's standing link choices sit on a route a device key does not open; the device
        // reads here what its uploads get when they do not say, to preset its own choice.
        var (linksEnabled, defaultAudience) = await links.AccountDefaultsAsync(ctx.UserId, ct);
        var settings = options.Value;
        return TypedResults.Ok(new SurveyUploadCapabilitiesDto(
            ContractVersion,
            Sources,
            settings.FileCap,
            settings.FileCountCap,
            SurveyUploadFiles.AcceptedExtensions,
            // Without a compiler, uploads are archived and their archive read, and nothing is
            // compiled; a device says so before the caver starts.
            compiler.IsAvailable
                ? new SurveyCompilerCapabilitiesDto(true, compiler.Version, SurveyOutputs.Catalogue)
                : new SurveyCompilerCapabilitiesDto(false, null, []),
            new SurveyCaveCreationCapabilitiesDto(
                settings.CaveCreation,
                settings.CaveCreation ? await DefaultCaveTypeIdAsync(db, settings, ct) : null,
                [Visibility.Private, Visibility.CavingGroup, Visibility.Authenticated, Visibility.Public]),
            new SurveyOutputCapabilitiesDto(SurveyOutputs.Catalogue, settings.DefaultOutputList()),
            PollIntervalSeconds,
            new SurveyPublicLinkCapabilitiesDto(linksEnabled, defaultAudience),
            // A point cloud is one file under a cap of its own, orders of magnitude above a
            // survey tool's; a device reads the scans' rules here rather than the survey's. A raw
            // recording is many files, each under the same per-file cap, with a total of its own.
            new SurveyPointCloudCapabilitiesDto(
                scans.Value.UploadCap,
                1,
                SurveyUploadFiles.AcceptedExtensionsFor(SurveyOrigin.PointCloud),
                new SurveyRecordingCapabilitiesDto(
                    scans.Value.UploadCap,
                    scans.Value.RawUploadCap,
                    scans.Value.RawFileCap,
                    SurveyUploadFiles.AcceptedExtensionsFor(SurveyOrigin.Mandeye),
                    ScanStorageNeeds.OdometryWorkerFactor))));
    }

    private static async Task<Results<Ok<SurveyUploadDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        IOptions<SurveyUploadOptions> options,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await VisibleUploadAsync(db, access, protection, ctx, id, ct);
        if (found is not null)
        {
            var writable = await SurveyModelAccess.WritableAsync(access, ctx, found.Cave, ct);
            return TypedResults.Ok(await ToDtoAsync(db, tokens, links, options.Value, found.Upload, found.Cave, writable, ct));
        }

        // The one who sent it keeps sight of how their own upload went after losing the cave's
        // exact position: a caver whose upload failed has to be able to read why. Only the run's
        // state is theirs then — everything that draws, lists or links the survey's stations is the
        // position the protection now withholds from them, and stays withheld.
        var own = await OwnUploadAsync(db, access, ctx, id, ct);
        return own is null
            ? ApiProblems.NotFound(NotFoundCode)
            : TypedResults.Ok(await ToDtoAsync(db, tokens, links, options.Value, own.Upload, own.Cave, writable: false, ct, exact: false));
    }

    /// <summary>
    /// The caller's own upload on a cave they may still read but no longer place exactly — or null
    /// in every other case, so the answer is the same not-found as for anybody else's.
    /// </summary>
    private static async Task<VisibleUpload?> OwnUploadAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid id, CancellationToken ct)
    {
        var upload = await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.RequestedBy == ctx.UserId, ct);
        var cave = upload is null ? null : await CaveAsync(db, upload.CaveFeatureId, ct);
        return upload is not null && cave is not null
            && await SurveyModelVisibility.SentAsync(access, ctx, upload, cave, ct)
            ? new VisibleUpload(upload, cave)
            : null;
    }

    private static async Task<Results<Accepted<SurveyUploadDto>, UnauthorizedHttpResult, ProblemHttpResult>> CompleteAsync(
        Guid id,
        SilexGisDbContext db,
        IOptions<SurveyUploadOptions> options,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await VisibleUploadAsync(db, access, protection, ctx, id, ct);
        if (found is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, found.Cave, ct))
        {
            return ApiProblems.Forbidden();
        }

        var upload = found.Upload;
        var now = clock.GetUtcNow();

        // A repeat of a completion that already went through — the answer to the first was lost
        // on the way back — is answered with where the upload now stands, not refused.
        if (upload.Status is SurveyUploadStatus.Queued or SurveyUploadStatus.Running
            or SurveyUploadStatus.Succeeded or SurveyUploadStatus.Failed)
        {
            return Accepted(await ToDtoAsync(db, tokens, links, options.Value, upload, found.Cave, writable: true, ct));
        }

        if (upload.Status != SurveyUploadStatus.Receiving)
        {
            return ApiProblems.Conflict(NotReceivingCode, "This upload was abandoned; open a new one.");
        }

        if (now >= upload.ExpiresAt)
        {
            return Expired();
        }

        var missing = await db.SurveyUploadFiles.AsNoTracking()
            .Where(f => f.SurveyUploadId == upload.Id && f.Status != SurveyUploadFileStatus.Stored)
            .OrderBy(f => f.Name)
            .Select(f => f.Name)
            .ToListAsync(ct);
        if (missing.Count > 0)
        {
            return ApiProblems.BadRequest(
                FilesMissingCode,
                $"These declared files have not arrived: {string.Join(", ", missing)}.",
                "files",
                missing);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Another completion of the same upload may have got here first, between the status
            // read above and now. The row decides; the one that finds the upload no longer
            // receiving is a repeat, and is answered as one with where the upload now stands.
            if (!await SurveyUploadWrites.HoldReceivingAsync(db, upload.Id, ct))
            {
                await transaction.RollbackAsync(ct);
                await db.Entry(upload).ReloadAsync(ct);
                return upload.Status == SurveyUploadStatus.Abandoned
                    ? ApiProblems.Conflict(NotReceivingCode, "This upload was abandoned; open a new one.")
                    : Accepted(await ToDtoAsync(db, tokens, links, options.Value, upload, found.Cave, writable: true, ct));
            }

            upload.Status = SurveyUploadStatus.Queued;
            upload.Stage = null;
            upload.Progress = 0;
            upload.Message = null;
            Queue(db, upload);
            await CloseBatchAsync(db, upload.UploadBatchId, now, ct);

            // The public link is made with the completion, in the same save, by whoever completes
            // it: the cave's protection is known by now, a cave the upload made included.
            await links.MintAtCompletionAsync(access, ctx, upload, found.Cave, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return Accepted(await ToDtoAsync(db, tokens, links, options.Value, upload, found.Cave, writable: true, ct));
    }

    private static async Task<Results<Accepted<SurveyUploadDto>, UnauthorizedHttpResult, ProblemHttpResult>> RerunAsync(
        Guid id,
        SurveyUploadRerunRequest? request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        IOptions<SurveyUploadOptions> options,
        ITypedPropertiesValidator schemas,
        ProcessingProfileResolver profiles,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await VisibleUploadAsync(db, access, protection, ctx, id, ct);
        if (found is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, found.Cave, ct))
        {
            return ApiProblems.Forbidden();
        }

        var upload = found.Upload;
        switch (upload.Status)
        {
            case SurveyUploadStatus.Queued or SurveyUploadStatus.Running:
                return ApiProblems.Conflict(RunInProgressCode, "This upload's processing is already queued or running.");
            case SurveyUploadStatus.Receiving or SurveyUploadStatus.Abandoned:
                return ApiProblems.Conflict(NotCompletedCode, "Only an upload whose files all arrived can be run again.");
            default:
                break;
        }

        // A repository's build belongs to the build that made it: its compile and its import are
        // steps of that build, and a run of the version alone would redo them apart from it.
        if (IsRepositoryBuild(upload))
        {
            return ApiProblems.Conflict(RerunNotOfferedCode, "This version is a repository's build; build the repository again instead.");
        }

        // A point cloud's options are its recipe, which a survey's pipeline request says nothing
        // about. A choice of how much to show makes a new recipe; a step to do again without one
        // keeps the recipe the upload has, thinning included, and only marks the step. Profiles
        // named are then copied into whichever recipe that is.
        IReadOnlyDictionary<string, Guid> chosenProfiles = new Dictionary<string, Guid>();
        if (ScanOrigins.IsScan(upload.Source))
        {
            var current = ScanRecipes.FromOptionsJson(upload.Options);
            // A surface asked for once belongs to the run that was asked for it. One that failed or
            // was refused left its request in the stored recipe; a later run, perhaps by somebody
            // who may not write to the cave it names, must not make that wall mesh unasked.
            if (current is not null && (current.Surface is not null || current.Steps.Any(s => s.StepId == MeshSurfaceStep.StepId)))
            {
                current = PointCloudRecipes.WithoutSurface(current);
                upload.Options = ScanRecipes.ToOptionsJson(current);
            }

            // A step asked to be done again was asked of the last run. It stays on the recipe while
            // that run may be stopped and taken up again, and ends when somebody asks for another.
            if (current?.RerunFrom is not null)
            {
                current = current with { RerunFrom = null };
                upload.Options = ScanRecipes.ToOptionsJson(current);
            }

            ScanRecipe? rebuilt = null;
            if (request?.Display is { } display)
            {
                // A recording keeps the odometry parameters it was processed with: a new choice
                // of how much to show changes what follows the export, not the odometry.
                var choice = new PointCloudDisplayChoice(display.Method, display.VoxelCm, display.EveryNth);
                // A refined session's recipe has no odometry to keep: it starts at the export.
                var recipe = upload.Source != SurveyOrigin.Mandeye
                    ? PointCloudRecipes.For(schemas, choice, request.FromStep, out var errors)
                    : PointCloudRecipes.StartsFromSession(current)
                        ? PointCloudRecipes.ForRefinedSession(schemas, choice, request.FromStep, out errors)
                        : PointCloudRecipes.ForRecording(
                            schemas, choice, request.FromStep, current?.Steps.FirstOrDefault(s => s.StepId == HdmappingOdometryStep.StepId), out errors);
                if (recipe is null)
                {
                    return ApiProblems.BadRequest(DisplayInvalidCode, string.Join("; ", errors));
                }

                // Every other step keeps the values the upload had, a profile's included; only
                // the thinning is the new choice. Profiles named in the request are laid over after.
                // The steps the upload has done on another computer stay so.
                rebuilt = current is null
                    ? recipe
                    : recipe with
                    {
                        Steps = [.. recipe.Steps.Select(s => s.StepId == PointCloudDownsampleStep.StepId
                            ? s
                            : current.Steps.FirstOrDefault(c => c.StepId == s.StepId) ?? s)],
                        External = current.External,
                    };
            }
            else if (request?.FromStep is not null || request?.Profiles is { Count: > 0 })
            {
                var kept = current
                    ?? (upload.Source == SurveyOrigin.Mandeye
                        ? PointCloudRecipes.ForRecording(schemas, null, null, null, out _)!
                        : PointCloudRecipes.Default(schemas));
                rebuilt = kept with { RerunFrom = request?.FromStep };
            }

            if (rebuilt is not null)
            {
                var (resolution, profileProblem) = await profiles.ApplyAsync(ctx, rebuilt, request?.Profiles, ct);
                if (profileProblem is not null)
                {
                    return ApiProblems.BadRequest(profileProblem.Code, profileProblem.Detail);
                }

                chosenProfiles = resolution!.Chosen;
                upload.Options = ScanRecipes.ToOptionsJson(resolution.Recipe);
            }
        }
        else if (request?.Pipeline is { } pipeline)
        {
            // The outputs the uploader always asks for stay asked for, whoever runs it again.
            var asked = await RunOptionsAsync(db, options.Value, upload.RequestedBy, pipeline, ct);
            if (asked.Problem is { } problem)
            {
                return problem;
            }

            upload.Options = JsonSerializer.Serialize(asked.Options, JsonSerializerOptions.Web);
        }

        // The last run's results are cleared by a direct update, so the audited save below records
        // only the human act — queued again, and with which options — and none of what was cleared.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await SurveyUploadWrites.ClearRunAsync(db, upload.Id, ct))
            {
                return ApiProblems.Conflict(RunInProgressCode, "This upload's processing is already queued or running.");
            }

            upload.Status = SurveyUploadStatus.Queued;
            Queue(db, upload);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await profiles.RememberAsync(ctx.UserId, chosenProfiles, ct);
        await db.Entry(upload).ReloadAsync(ct);

        return Accepted(await ToDtoAsync(db, tokens, links, options.Value, upload, found.Cave, writable: true, ct));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> AbandonAsync(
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

        var found = await VisibleUploadAsync(db, access, protection, ctx, id, ct);
        if (found is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, found.Cave, ct))
        {
            return ApiProblems.Forbidden();
        }

        var upload = found.Upload;
        if (upload.Status == SurveyUploadStatus.Abandoned)
        {
            return TypedResults.NoContent();
        }

        if (upload.Status != SurveyUploadStatus.Receiving)
        {
            return ApiProblems.Conflict(
                NotReceivingCode, "Every file of this upload arrived; a completed upload is not abandoned, and it cannot be deleted yet.");
        }

        // Only the session ends. What arrived stays archived: it is the caver's survey, and
        // taking it away is an act of its own on the cave page.
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // A completion may have queued the run between the status read above and now; the
            // row decides, as it does between two completions, and the later writer finds the
            // upload no longer receiving instead of writing over what the other committed.
            if (!await SurveyUploadWrites.HoldReceivingAsync(db, upload.Id, ct))
            {
                await transaction.RollbackAsync(ct);
                await db.Entry(upload).ReloadAsync(ct);
                return upload.Status == SurveyUploadStatus.Abandoned
                    ? TypedResults.NoContent()
                    : ApiProblems.Conflict(
                        NotReceivingCode, "Every file of this upload arrived; a completed upload is not abandoned, and it cannot be deleted yet.");
            }

            upload.Status = SurveyUploadStatus.Abandoned;
            upload.FinishedAt = now;
            await CloseBatchAsync(db, upload.UploadBatchId, now, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<SurveyUploadPageDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        Guid? caveId,
        Guid? caveSurveyId,
        string? source,
        bool? mine,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var query = db.SurveyUploads.AsNoTracking();
        if (caveId is { } cave)
        {
            query = query.Where(u => u.CaveFeatureId == cave);
        }

        if (caveSurveyId is { } survey)
        {
            query = query.Where(u => u.CaveSurveyId == survey);
        }

        if (!string.IsNullOrEmpty(source))
        {
            if (!RouteEnums.TryParse<SurveyOrigin>(source, out var origin))
            {
                return RouteEnums.Invalid<SurveyOrigin>("source");
            }

            query = query.Where(u => u.Source == origin);
        }

        if (mine == true)
        {
            query = query.Where(u => u.RequestedBy == ctx.UserId);
        }

        // The caves these uploads hang on, reduced to those whose survey the caller may see:
        // readable, and placed exactly. Everything after is counted and paged within that set
        // only, so neither a row nor the total says anything about a cave kept from the caller.
        var caveIds = await query.Select(u => u.CaveFeatureId).Distinct().ToListAsync(ct);
        var readable = await db.Features.AsNoTracking()
            .Where(f => caveIds.Contains(f.Id) && f.Kind == FeatureKind.Cave && f.DeletedAt == null)
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .Select(f => new { f.Id, f.Name })
            .ToListAsync(ct);
        var exact = await protection.ExactViewIdsAsync(ctx, [.. readable.Select(r => r.Id)], ct);
        var caveNames = readable.Where(r => exact.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name ?? "");
        var visibleCaves = caveNames.Keys.ToList();

        var size = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        var number = Math.Max(1, page ?? 1);
        var visible = query.Where(u => visibleCaves.Contains(u.CaveFeatureId));
        var total = await visible.CountAsync(ct);
        var rows = await visible
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)
            .Skip(Paging.Offset(number, size))
            .Take(size)
            .ToListAsync(ct);

        var uploadIds = rows.Select(r => r.Id).ToList();
        var surveyIds = rows.Select(r => r.CaveSurveyId).Distinct().ToList();
        var titles = await db.CaveSurveys.AsNoTracking()
            .Where(s => surveyIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Title, ct);
        var files = await db.SurveyUploadFiles.AsNoTracking()
            .Where(f => uploadIds.Contains(f.SurveyUploadId)
                && f.Status == SurveyUploadFileStatus.Stored
                && f.DocumentId != null
                && (f.Role == SurveyUploadFileRole.Archive || f.Role == SurveyUploadFileRole.TherionSource))
            .OrderBy(f => f.Name)
            .ToListAsync(ct);
        var revisions = await CurrentRevisionsAsync(db, [.. files.Select(f => f.DocumentId!.Value)], ct);
        var labels = await ProfileDirectory.ResolveLabelsAsync(db, user, rows.Select(r => r.RequestedBy), ct);
        var openLinks = await links.OpenLinksAsync([.. rows.Select(r => (r.Id, r.CaveFeatureId, r.Source))], ct);
        var clouds = await PointCloudsOfAsync(db, [.. rows.Where(r => ScanOrigins.IsScan(r.Source)).Select(r => r.Id)], ct);

        SurveyUploadListFileDto? Listed(SurveyUploadFile f) =>
            revisions.TryGetValue(f.DocumentId!.Value, out var r)
                ? new SurveyUploadListFileDto(f.Name, r.SizeBytes, ContentUrl(tokens, r.FileId))
                : null;

        var items = rows.Select(u =>
        {
            var own = files.Where(f => f.SurveyUploadId == u.Id).ToList();
            return new SurveyUploadListItemDto(
                u.Id,
                u.CaveFeatureId,
                caveNames[u.CaveFeatureId],
                new SurveyUploadCaveSurveyDto(u.CaveSurveyId, titles.GetValueOrDefault(u.CaveSurveyId, u.SurveyTitle)),
                u.VersionAt,
                u.Source,
                u.SurveyTitle,
                u.SurveyName,
                u.SurveyDate,
                new SurveyUploadUploaderDto(u.RequestedBy, labels.GetValueOrDefault(u.RequestedBy, "")),
                u.Status,
                u.CreatedAt,
                own.Where(f => f.Role == SurveyUploadFileRole.Archive).Select(Listed).FirstOrDefault(x => x is not null),
                [.. own.Where(f => f.Role == SurveyUploadFileRole.TherionSource).Select(Listed).OfType<SurveyUploadListFileDto>()],
                // Everybody listed here holds the exact position (see above), so the facts are whole.
                clouds.TryGetValue(u.Id, out var cloud) ? PointCloudDto(tokens, cloud.ModelId, cloud.ConvertedFileId, cloud.Facts, exact: true) : null,
                SurveyUploadLinks.StatusPage(u.CaveFeatureId, u.CaveSurveyId, u.Id),
                openLinks.GetValueOrDefault(u.Id));
        }).ToList();

        return TypedResults.Ok(new SurveyUploadPageDto(items, total, number, size));
    }

    // ---- shared by the handlers of this slice ----

    private sealed record VisibleUpload(SurveyUpload Upload, Feature Cave);

    /// <summary>
    /// The upload, tracked, with its cave — or null when either is missing or the caller may not
    /// see the cave's survey. One answer for all of those, so a refusal never says which.
    /// </summary>
    private static async Task<VisibleUpload?> VisibleUploadAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        Guid id,
        CancellationToken ct)
    {
        var upload = await db.SurveyUploads.FirstOrDefaultAsync(u => u.Id == id, ct);
        var cave = upload is null ? null : await CaveAsync(db, upload.CaveFeatureId, ct);
        return upload is not null && cave is not null
            && await SurveyModelAccess.VisibleAsync(access, protection, ctx, cave, ct)
            ? new VisibleUpload(upload, cave)
            : null;
    }

    private static Task<Feature?> CaveAsync(SilexGisDbContext db, Guid id, CancellationToken ct) =>
        db.Features.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == id && f.Kind == FeatureKind.Cave && f.DeletedAt == null, ct);

    /// <summary>
    /// The processing job for an upload, added to the same save as the status change that asks
    /// for it. No requester is named: the generic "your job finished" notice would arrive with
    /// nothing to say about a survey, and the notice an upload deserves links to its own page.
    /// </summary>
    private static void Queue(SilexGisDbContext db, SurveyUpload upload) =>
        db.ProcessingJobs.Add(new ProcessingJob
        {
            // A point cloud waits on a worker for minutes to hours, so its run goes on the
            // scans' lane under a kind of its own; the run itself is the same.
            Kind = ScanOrigins.IsScan(upload.Source) ? ProcessingJobKinds.PointCloudPipeline : ProcessingJobKinds.SurveyUploadPipeline,
            Payload = JsonSerializer.Serialize(new SurveyUploadPipelinePayload(upload.Id), JsonSerializerOptions.Web),
        });

    private static async Task CloseBatchAsync(SilexGisDbContext db, Guid batchId, DateTimeOffset now, CancellationToken ct)
    {
        var batch = await db.UploadBatches.FirstOrDefaultAsync(b => b.Id == batchId, ct);
        if (batch is { Status: UploadBatchStatus.Open })
        {
            batch.Status = UploadBatchStatus.Completed;
            batch.CompletedAt = now;
        }
    }

    private static Accepted<SurveyUploadDto> Accepted(SurveyUploadDto dto) =>
        TypedResults.Accepted($"/api/v1/survey-uploads/{dto.Id}", dto);

    private static ProblemHttpResult Expired() =>
        TypedResults.Problem(
            detail: "This upload waited too long for its files and was closed; open a new one.",
            statusCode: StatusCodes.Status410Gone,
            extensions: new Dictionary<string, object?> { ["code"] = ExpiredCode });

    /// <summary>The cave type a cave made from an upload gets when it names none.</summary>
    private static async Task<long?> DefaultCaveTypeIdAsync(
        SilexGisDbContext db, SurveyUploadOptions settings, CancellationToken ct)
    {
        if (settings.DefaultCaveTypeId is { } configured
            && await db.CaveTypes.AnyAsync(t => t.Id == configured, ct))
        {
            return configured;
        }

        var ordinary = await db.CaveTypes.AsNoTracking()
            .Where(t => t.Code == "cave")
            .Select(t => (long?)t.Id)
            .FirstOrDefaultAsync(ct);
        return ordinary ?? await db.CaveTypes.AsNoTracking()
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => (long?)t.Id)
            .FirstOrDefaultAsync(ct);
    }

    private sealed record AskedRun(SurveyUploadRunOptions? Options, ProblemHttpResult? Problem);

    /// <summary>
    /// What a run is asked to do: the request's outputs (or the installation's defaults) with the
    /// account's and the installation's always-produced outputs added.
    /// </summary>
    private static async Task<AskedRun> RunOptionsAsync(
        SilexGisDbContext db,
        SurveyUploadOptions settings,
        Guid userId,
        SurveyUploadPipelineRequest? pipeline,
        CancellationToken ct)
    {
        var requested = pipeline?.Outputs;
        if (requested is not null && SurveyOutputs.Unknown(requested) is { Count: > 0 } unknown)
        {
            return new AskedRun(null, ApiProblems.BadRequest(
                OutputUnknownCode,
                $"Not in the output catalogue: {string.Join(", ", unknown)}.",
                "outputs",
                unknown));
        }

        var account = await db.SurveyUploadPreferences.AsNoTracking()
            .Where(p => p.UserId == userId)
            .Select(p => p.AlwaysOutputs)
            .FirstOrDefaultAsync(ct) ?? [];
        var outputs = SurveyOutputs.Effective(
            requested?.Select(o => o.Trim().ToLowerInvariant()).ToList(),
            settings.DefaultOutputList(),
            account,
            settings.AlwaysOutputList());

        return new AskedRun(
            new SurveyUploadRunOptions(
                pipeline?.Compile ?? true,
                outputs,
                pipeline?.MapScale ?? SurveyUploadRunOptions.DefaultMapScale),
            null);
    }

    private static SurveyUploadRunOptions ReadOptions(SurveyUpload upload)
    {
        try
        {
            return JsonSerializer.Deserialize<SurveyUploadRunOptions>(upload.Options, JsonSerializerOptions.Web)
                ?? new SurveyUploadRunOptions(true, [], SurveyUploadRunOptions.DefaultMapScale);
        }
        catch (JsonException)
        {
            return new SurveyUploadRunOptions(true, [], SurveyUploadRunOptions.DefaultMapScale);
        }
    }

    private static async Task<SurveyUploadDto> ToDtoAsync(
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        SurveyUploadOptions settings,
        SurveyUpload upload,
        Feature cave,
        bool writable,
        CancellationToken ct,
        bool exact = true)
    {
        var title = await db.CaveSurveys.AsNoTracking()
            .Where(s => s.Id == upload.CaveSurveyId)
            .Select(s => s.Title)
            .FirstOrDefaultAsync(ct) ?? upload.SurveyTitle;
        var files = await db.SurveyUploadFiles.AsNoTracking()
            .Where(f => f.SurveyUploadId == upload.Id)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Name)
            .ToListAsync(ct);
        var revisions = await CurrentRevisionsAsync(
            db, [.. files.Where(f => f.DocumentId is not null).Select(f => f.DocumentId!.Value)], ct);
        // A point cloud's options are its recipe, which says nothing a survey run's options say.
        var options = ScanOrigins.IsScan(upload.Source)
            ? new SurveyUploadRunOptions(false, [], SurveyUploadRunOptions.DefaultMapScale)
            : ReadOptions(upload);
        var cloud = ScanOrigins.IsScan(upload.Source)
            ? (await PointCloudsOfAsync(db, [upload.Id], ct)).GetValueOrDefault(upload.Id)
            : null;

        // The uploaded original of a point cloud is the one file a reader may take without the
        // exact position: it carries none unless its header names a coordinate system, and then
        // it is the position itself. Until the header has been read, it is treated as if it did.
        // The facts describe the bytes the run read; a later revision of the same document may
        // be another file altogether, so without the exact position the link is offered only
        // while the document's current revision is still the file the run inspected.
        // A raw recording's files follow the cloud's georeferencing: they are location-free
        // unless the recording holds GNSS positions. The facts of a recording describe the
        // recording as a whole, so no revision-currency test applies to its files.
        bool MayLink(SurveyUploadFile f) =>
            exact
            || (upload.Source == SurveyOrigin.PointCloud
                && f.Role == SurveyUploadFileRole.Archive
                && cloud is { Facts.IsGeoreferenced: false }
                && f.DocumentId is { } inspected
                && revisions.TryGetValue(inspected, out var current)
                && current.FileId == cloud.FileId)
            || (upload.Source == SurveyOrigin.Mandeye
                && f.Role == SurveyUploadFileRole.Archive
                // A refined session holds the scanner's path, which is a position whatever the
                // cloud's header says: like the session a run makes, it needs the exact location.
                && !MandeyeRecording.IsSessionName(f.Name)
                && cloud is { Facts.IsGeoreferenced: false });

        // What the run produced is listed apart from what the device sent and what the run was
        // compiled from, in the order the run stored it.
        var produced = files.Where(f => f.Role is SurveyUploadFileRole.Output or SurveyUploadFileRole.Log).ToList();
        var modelIds = produced.Where(f => f.SurveyModelId is not null).Select(f => f.SurveyModelId!.Value).ToList();
        var models = modelIds.Count == 0
            ? []
            : await db.SurveyModels.AsNoTracking()
                .Where(m => modelIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, m => m.Status, ct);
        var artefacts = new List<SurveyUploadArtefactDto>();
        foreach (var f in produced)
        {
            var kind = f.Role == SurveyUploadFileRole.Log ? SurveyUploadArtefacts.LogKind : f.Output ?? "";
            var error = f.RefusalCode is { } refusal ? new SurveyUploadErrorDto(refusal, SurveyPipelineNotes.ForArtefact(refusal)) : null;
            if (f.Status == SurveyUploadFileStatus.Refused && error is not null)
            {
                // Asked for and not produced: listed, with no file, so a screen can say which.
                artefacts.Add(new SurveyUploadArtefactDto(kind, f.Name, null, null, null, null, null, null, null, error));
                continue;
            }

            if (f.Status != SurveyUploadFileStatus.Stored || f.DocumentId is not { } d || !revisions.TryGetValue(d, out var revision)
                || !SurveyUploadArtefacts.Listable(f.Output, f.SurveyModelId))
            {
                continue;
            }

            SurveyModelStatus? modelStatus = f.SurveyModelId is { } m && models.TryGetValue(m, out var status) ? status : null;
            artefacts.Add(new SurveyUploadArtefactDto(
                kind,
                f.Name,
                revision.SizeBytes,
                exact ? ContentUrl(tokens, revision.FileId) : null,
                f.SurveyModelId,
                f.SurveyModelId is null && f.SurveySourceId is null ? f.DocumentId : null,
                f.SurveySourceId,
                null,
                modelStatus,
                error));
        }

        // The link's address goes to everybody who may read the upload: they may already download
        // every file the link shows.
        // Not to an uploader without the exact position: the link's page shows what they may no
        // longer download.
        var (publicLink, publicLinkRefusal) = await links.StateAsync(upload, showAddress: exact, ct);

        // The scan's latest session, whichever way it came — made by the odometry, sent back for
        // a step done elsewhere, or sent as a refined version — offered only with the exact location.
        Guid? sessionFileId = cloud is not null && exact
            ? await db.ScanArtifacts.AsNoTracking()
                .Where(a => a.SurveyUploadId == upload.Id && a.Kind == ScanArtifactKind.HdmSession)
                .OrderByDescending(a => a.CreatedAt)
                .Select(a => (Guid?)a.FileId)
                .FirstOrDefaultAsync(ct)
            : null;
        var hasCentreline = cloud is not null && exact
            && await db.ScanArtifacts.AsNoTracking()
                .AnyAsync(a => a.SurveyUploadId == upload.Id && a.Kind == ScanArtifactKind.Centreline, ct);

        // The pictures carry no coordinate, but a plan and a profile to scale are the passage's shape:
        // like the cave's other measured shapes, they take the exact location.
        var pictures = exact && cloud?.Facts.Pictures is { } drawn
            ? await PicturesDtoAsync(db, tokens, upload.Id, drawn, ct)
            : null;

        return new SurveyUploadDto(
            upload.Id,
            upload.Status,
            upload.Stage,
            upload.Progress,
            upload.Message,
            upload.ErrorCode is { } code ? new SurveyUploadErrorDto(code, upload.ErrorMessage) : null,
            new SurveyUploadCaveDto(cave.Id, cave.Name ?? "", $"/caves/{cave.Id}"),
            new SurveyUploadCaveSurveyDto(upload.CaveSurveyId, title),
            upload.VersionAt,
            upload.CreatedCave,
            new SurveyUploadSurveyDto(upload.SurveyTitle, upload.SurveyName, upload.SurveyDate, upload.Team),
            cloud is null ? null : PointCloudDto(tokens, cloud.ModelId, cloud.ConvertedFileId, cloud.Facts, exact) with
            {
                SessionUrl = sessionFileId is { } session ? ContentUrl(tokens, session) : null,
                HasCentreline = hasCentreline,
                Pictures = pictures,
            },
            [.. files.Where(f => f.Role is not (SurveyUploadFileRole.Output or SurveyUploadFileRole.Log)).Select(f => new SurveyUploadFileDto(
                f.Name,
                f.Role,
                f.Status,
                f.DeclaredSize,
                f.ReceivedSize,
                f.Sha256,
                f.RefusalCode,
                f.SurveySourceId,
                f.DocumentId,
                MayLink(f) && f.DocumentId is { } doc && revisions.TryGetValue(doc, out var r) ? ContentUrl(tokens, r.FileId) : null))],
            artefacts,
            upload.CompilerVersion is { } compiler ? new SurveyUploadCompilerDto(compiler) : null,
            options.Outputs,
            options.Compile,
            // The compiler's own words over the caver's files: station names and fixed
            // coordinates can appear in them, and they are the cave's writers' to read.
            writable ? upload.LogTail : null,
            SurveyUploadLinks.StatusPage(cave.Id, upload.CaveSurveyId, upload.Id),
            publicLink,
            publicLinkRefusal,
            await OlderVersionsAsync(db, upload.CaveSurveyId, settings, ct),
            upload.CreatedAt,
            upload.ExpiresAt,
            upload.StartedAt,
            upload.FinishedAt,
            writable ? await ExternalWaitDtoAsync(db, upload, ct) : null,
            IsRepositoryBuild(upload) ? true : null,
            await ModelTakenOverAsync(db, upload, ct) ? true : null,
            StopIsAsked(upload) ? true : null,
            await StepsOfLastRunAsync(db, upload, ct));
    }

    /// <summary>
    /// Whether an applied publication took this version's model over. Only a version a Therion build
    /// made can have been: the publication's result records the version it took the model from, and
    /// is searched by that record alone.
    /// </summary>
    private static async Task<bool> ModelTakenOverAsync(SilexGisDbContext db, SurveyUpload upload, CancellationToken ct)
    {
        if (upload.Source != SurveyOrigin.Therion)
        {
            return false;
        }

        var marker = JsonSerializer.Serialize(new { actions = new[] { new { notes = new { adoptedFromVersion = upload.Id } } } });
        return await db.PipelinePublications.AsNoTracking()
            .AnyAsync(p => p.Status == PipelinePublicationStatus.Applied && EF.Functions.JsonContains(p.Result, marker), ct);
    }

    /// <summary>Whether the upload is a version a repository's build made, which only a build of the repository runs again.</summary>
    private static bool IsRepositoryBuild(SurveyUpload upload) =>
        upload.Source == SurveyOrigin.Therion && RepositoryBuildOptions.Read(upload.Options) is not null;

    /// <summary>
    /// The step a scan's run waits for, with each product's names and whether it has arrived; null
    /// when the run is not stopped before a step done elsewhere. A product counts as arrived when
    /// an artefact of its kind is recorded for the step, its parameters and exactly the inputs the
    /// wait names — what the run that carries on will reuse.
    /// </summary>
    private static async Task<SurveyUploadExternalWaitDto?> ExternalWaitDtoAsync(SilexGisDbContext db, SurveyUpload upload, CancellationToken ct)
    {
        if (WaitOf(upload) is not { } waiting)
        {
            return null;
        }

        var made = await db.ScanArtifacts.AsNoTracking()
            .Where(a => a.SurveyUploadId == upload.Id && a.StepId == waiting.Step.StepId && a.ParamsHash == waiting.Step.ParamsHash)
            .Select(a => new { a.Kind, a.InputArtifactIds })
            .ToListAsync(ct);
        var inputs = waiting.Wait.InputArtifactIds.ToHashSet();
        var arrived = made
            .Where(a => a.InputArtifactIds.Length == inputs.Count && a.InputArtifactIds.All(inputs.Contains))
            .Select(a => a.Kind)
            .ToHashSet();
        return new SurveyUploadExternalWaitDto(
            waiting.Step.StepId,
            waiting.Definition.DisplayName,
            waiting.Definition.Tool,
            [.. waiting.Definition.Outputs.Select(kind => new SurveyUploadExternalOutputDto(ScanExternalOutputs.NamesFor(kind), arrived.Contains(kind)))]);
    }

    private sealed record Revision(Guid FileId, long SizeBytes);

    /// <param name="FileId">The stored file whose header the facts were read from.</param>
    private sealed record PointCloudOfUpload(Guid ModelId, Guid FileId, Guid? ConvertedFileId, PointCloudFacts Facts);

    /// <summary>The point-cloud model of each of these uploads whose header has been read, by upload.</summary>
    private static async Task<Dictionary<Guid, PointCloudOfUpload>> PointCloudsOfAsync(
        SilexGisDbContext db, IReadOnlyList<Guid> uploadIds, CancellationToken ct)
    {
        if (uploadIds.Count == 0)
        {
            return [];
        }

        var formats = SurveyModelKinds.FormatsOf(SurveyModelKind.PointCloud);
        var models = await db.SurveyModels.AsNoTracking()
            .Where(m => m.SurveyUploadId != null && uploadIds.Contains(m.SurveyUploadId.Value) && formats.Contains(m.Format))
            .Select(m => new { m.Id, UploadId = m.SurveyUploadId!.Value, m.FileId, m.ConvertedFileId, m.PointCloud })
            .ToListAsync(ct);
        var found = new Dictionary<Guid, PointCloudOfUpload>();
        foreach (var m in models)
        {
            if (PointCloudFacts.FromJson(m.PointCloud) is { } facts)
            {
                found[m.UploadId] = new PointCloudOfUpload(m.Id, m.FileId, m.ConvertedFileId, facts);
            }
        }

        return found;
    }

    private static async Task<SurveyUploadPointCloudPicturesDto?> PicturesDtoAsync(
        SilexGisDbContext db, IFileAccessTokenService tokens, Guid uploadId, PointCloudPictures drawn, CancellationToken ct)
    {
        var files = await db.ScanArtifacts.AsNoTracking()
            .Where(a => a.SurveyUploadId == uploadId && (a.Kind == ScanArtifactKind.PlanImage || a.Kind == ScanArtifactKind.ProfileImage))
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new { a.Kind, a.FileId })
            .ToListAsync(ct);
        var plan = files.FirstOrDefault(f => f.Kind == ScanArtifactKind.PlanImage);
        if (plan is null)
        {
            return null;
        }

        var profile = files.FirstOrDefault(f => f.Kind == ScanArtifactKind.ProfileImage);
        return new SurveyUploadPointCloudPicturesDto(
            ContentUrl(tokens, plan.FileId),
            profile is null ? null : ContentUrl(tokens, profile.FileId),
            drawn.ColourBy,
            drawn.ValueLow,
            drawn.ValueHigh,
            drawn.PixelM,
            drawn.PlanSize,
            profile is null ? null : drawn.ProfilePixelM,
            profile is null ? null : drawn.ProfileSize,
            profile is null ? null : drawn.ProfileLengthM);
    }

    /// <summary>
    /// The facts as the caller may see them. The extent's size is a measurement and goes to
    /// everybody; where the extent lies, and the coordinate system that makes it a place, are the
    /// position, shown only with the exact-location right.
    /// </summary>
    private static SurveyUploadPointCloudDto PointCloudDto(
        IFileAccessTokenService tokens, Guid modelId, Guid? convertedFileId, PointCloudFacts facts, bool exact) => new(
        modelId,
        facts.PointCount,
        facts.PointFormat,
        facts.LasVersion,
        facts.Compressed,
        facts.HasRgb,
        facts.HasIntensity,
        [facts.Max[0] - facts.Min[0], facts.Max[1] - facts.Min[1], facts.Max[2] - facts.Min[2]],
        facts.IsGeoreferenced,
        exact && facts.Crs is { } crs ? new SurveyUploadPointCloudCrsDto(crs.HorizontalEpsg, crs.VerticalEpsg, crs.Wkt) : null,
        exact ? facts.Min : null,
        exact ? facts.Max : null,
        facts.GeneratingSoftware,
        facts.TileBytes,
        facts.TileCount,
        facts.TilerVersion,
        convertedFileId is { } tiles ? SurveyTileAddresses.Root(tokens, modelId, tiles) : null,
        facts.DisplayVoxelM,
        facts.DisplayEveryNth,
        facts.DisplayPointCount,
        exact ? facts.OriginShift : null,
        facts.Estimate is { } estimate
            ? new SurveyUploadPointCloudEstimateDto(
                EstimateRow(estimate.Full), [.. estimate.Voxels.Select(EstimateRow)])
            : null,
        facts.Advice is { } advice
            ? new SurveyUploadPointCloudAdviceDto(
                advice.Level.ToString().ToLowerInvariant(), advice.SuggestedVoxelCm, advice.WarnPoints, advice.AdvisePoints, advice.WarnTileBytes)
            : null,
        facts.Recording is { } recording
            ? new SurveyUploadRecordingDto(
                recording.ChunkCount,
                recording.SensorCount,
                recording.HasCalibration,
                recording.HasGnss,
                recording.DurationSeconds,
                recording.PointCount,
                recording.ImuHasHeader,
                recording.Bytes)
            : null);

    private static SurveyUploadPointCloudEstimateRowDto EstimateRow(PointCloudEstimateRow row) =>
        new(row.VoxelCm, row.Points, row.EstimatedTileBytes, row.EstimatedSeconds);

    /// <summary>
    /// What the versions of a survey older than its newest one hold of their runs' outputs. Counted
    /// by the uploaded file of each output's current revision — what the sweep would remove — and
    /// not the earlier revisions a run again left behind, which belong to the document's history.
    /// </summary>
    private static async Task<SurveyUploadOlderVersionsDto> OlderVersionsAsync(
        SilexGisDbContext db, Guid caveSurveyId, SurveyUploadOptions settings, CancellationToken ct)
    {
        var newest = await db.SurveyUploads.AsNoTracking()
            .Where(u => u.CaveSurveyId == caveSurveyId)
            .MaxAsync(u => (DateTimeOffset?)u.VersionAt, ct);
        var held = await (
            from upload in db.SurveyUploads.AsNoTracking()
            join file in db.SurveyUploadFiles.AsNoTracking() on upload.Id equals file.SurveyUploadId
            join version in db.DocumentVersions.AsNoTracking() on file.DocumentId equals version.DocumentId
            join stored in db.StoredFiles.AsNoTracking() on version.Id equals stored.DocumentVersionId
            where upload.CaveSurveyId == caveSurveyId && upload.VersionAt < newest
                && (file.Role == SurveyUploadFileRole.Output || file.Role == SurveyUploadFileRole.Log)
                && file.Status == SurveyUploadFileStatus.Stored
                && version.IsCurrent && stored.ConvertedFromFileId == null
            group stored.SizeBytes by upload.Id into perVersion
            select perVersion.Sum())
            .ToListAsync(ct);
        var size = held.Sum();
        var warnAt = settings.OlderVersionsWarnBytes();
        return new SurveyUploadOlderVersionsDto(
            held.Count, size, warnAt is { } limit && size > limit, warnAt, Math.Max(0, settings.KeepArtefactVersions));
    }

    /// <summary>The uploaded file of each document's current revision — not a rendition made from it.</summary>
    private static async Task<Dictionary<Guid, Revision>> CurrentRevisionsAsync(
        SilexGisDbContext db, List<Guid> documentIds, CancellationToken ct)
    {
        if (documentIds.Count == 0)
        {
            return [];
        }

        var rows = await (
            from version in db.DocumentVersions.AsNoTracking()
            join stored in db.StoredFiles.AsNoTracking() on version.Id equals stored.DocumentVersionId
            where documentIds.Contains(version.DocumentId) && version.IsCurrent && stored.ConvertedFromFileId == null
            select new { version.DocumentId, stored.Id, stored.SizeBytes })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, g => new Revision(g.First().Id, g.First().SizeBytes));
    }

    private static string ContentUrl(IFileAccessTokenService tokens, Guid fileId) =>
        $"/api/v1/files/{fileId}/content?token={Uri.EscapeDataString(tokens.CreateToken(fileId, FileDelivery.Full))}";

    /// <summary>
    /// Refuses a request that names a contract version this server does not serve. A request that
    /// names none is served: the web's own pages use these routes too, and speak the current one.
    /// </summary>
    private sealed class ContractFilter : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var sent = context.HttpContext.Request.Headers[ContractHeader].ToString().Trim();
            if (sent.Length == 0 || sent == ContractVersion.ToString(CultureInfo.InvariantCulture))
            {
                return next(context);
            }

            return ValueTask.FromResult<object?>(TypedResults.Problem(
                detail: $"This server speaks version {ContractVersion} of the survey upload exchange.",
                statusCode: StatusCodes.Status426UpgradeRequired,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = ContractUnsupportedCode,
                    ["contractVersion"] = ContractVersion,
                }));
        }
    }
}
