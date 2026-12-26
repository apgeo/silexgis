// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Karstnet;

/// <summary>
/// The analyses of a cave's passage network that somebody asks the karstnet worker for.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read by everyone who may read the cave</b>, as the network's other figures are: a dimension, an
/// exponent and the curve it was read off say how the passages are joined, never where they lie. The
/// one thing kept back from a reader who may not place the cave is which stations an analysis was
/// between, because the survey's stations are closed to that reader everywhere else.
/// </para>
/// <para>
/// <b>Asked for by whom the installation says.</b> The worker does one thing at a time, so this is
/// about who may occupy it, and a long analysis is started only by somebody who was told it is long.
/// </para>
/// </remarks>
public static class KarstAnalysisEndpoints
{
    public const string NotFoundCode = "karst_analysis.not_found";
    public const string NotEnabledCode = "karstnet.not_enabled";
    public const string NotMeasuredCode = "karst_analysis.not_measured";
    public const string TooLargeCode = "karst_analysis.too_large";
    public const string ConfirmCode = "karst_analysis.confirm_long_run";
    public const string StationUnknownCode = "karst_analysis.station_unknown";
    public const string TooManyWaitingCode = "karst_analysis.too_many_waiting";

    /// <summary>How many analyses one account may have waiting or running, so that nobody fills the queue for everybody.</summary>
    public const int MaxWaitingPerAccount = 10;

    public static RouteGroupBuilder MapKarstAnalysisEndpoints(this RouteGroupBuilder api)
    {
        var analyses = api.MapGroup("/caves/{caveId:guid}/karst-analyses").WithTags("Caves");
        analyses.MapGet("/", ListAsync)
            .WithName("listKarstAnalyses")
            .WithSummary("The analyses of one cave's passage network by the karstnet worker, what may be asked for and what it costs; for everyone who may read the cave.");
        analyses.MapPost("/", StartAsync)
            .WithValidation<KarstAnalysisRequest>()
            .WithName("startKarstAnalysis")
            .WithSummary("Asks for an analysis of a cave's passage network. Answers with the analysis there already is when the same was asked before, unless that one failed. Who may ask is an installation setting.");
        analyses.MapGet("/{analysisId:guid}/details", DetailsAsync)
            .WithName("getKarstAnalysisDetails")
            .WithSummary("One analysis leg by leg or station by station, placed on the survey. Withheld from a caller who may not place the cave exactly.");
        analyses.MapDelete("/{analysisId:guid}", DeleteAsync)
            .WithName("deleteKarstAnalysis")
            .WithSummary("Deletes an analysis, calling it off when it has not finished; for whoever asked for it and whoever may edit the cave.");
        return api;
    }

    private static async Task<Results<Ok<KarstAnalysesDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IAccessService access,
        FeatureProtection protection,
        IAppSettingsService settings,
        IOptions<KarstnetOptions> options,
        KarstnetHandoff handoff,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await SurveyModelAccess.ShapeReadableCaveAsync(db, access, ctx, caveId, ct) is not { } cave)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        var enabled = options.Value.Enabled;
        if (await SurveyTopologySql.ForCaveAsync(db, ctx, caveId, ct) is not { } network)
        {
            return TypedResults.Ok(new KarstAnalysesDto(
                enabled, false, false, false, false, null, 0, KarstAnalysisRules.ConfirmAboveSeconds, [], []));
        }

        var editor = await SurveyModelAccess.WritableAsync(access, ctx, cave, ct);
        var located = await SurveyModelAccess.LocationOpenAsync(protection, ctx, caveId, ct);
        var spelling = await SpellingAsync(db, network.SurveyModelId, ct);
        var rows = await db.KarstAnalyses.AsNoTracking()
            .Where(a => a.SurveyModelId == network.SurveyModelId)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Select(WithoutElements)
            .ToListAsync(ct);
        return TypedResults.Ok(new KarstAnalysesDto(
            enabled,
            enabled && handoff.WorkerAlive,
            true,
            enabled && MayRun(await settings.GetKarstAnalysesAsync(ct), ctx, editor),
            located,
            located ? network.SurveyModelId : null,
            network.NodeCount,
            KarstAnalysisRules.ConfirmAboveSeconds,
            [.. KarstAnalysisKinds.All.Select(kind =>
            {
                var defaults = KarstAnalysisRules.Complete(kind, null);
                return new KarstAnalysisKindDto(
                    kind,
                    defaults,
                    KarstAnalysisRules.EstimateSeconds(kind, network.NodeCount, defaults),
                    TooLarge(kind, network.NodeCount, KarstAnalysisRules.Least(kind), options.Value));
            })],
            [.. rows.Select(r => ToDto(r, ctx, editor, located, spelling))]));
    }

    private static async Task<Results<Ok<KarstAnalysisDto>, UnauthorizedHttpResult, ProblemHttpResult>> StartAsync(
        Guid caveId,
        KarstAnalysisRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IAccessService access,
        FeatureProtection protection,
        IAppSettingsService settings,
        IOptions<KarstnetOptions> options,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await SurveyModelAccess.ShapeReadableCaveAsync(db, access, ctx, caveId, ct) is not { } cave)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        var editor = await SurveyModelAccess.WritableAsync(access, ctx, cave, ct);
        if (!MayRun(await settings.GetKarstAnalysesAsync(ct), ctx, editor))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        if (!options.Value.Enabled)
        {
            return ApiProblems.Conflict(NotEnabledCode, "This installation does not run the karstnet worker.");
        }

        if (await SurveyTopologySql.ForCaveAsync(db, ctx, caveId, ct) is not { } network)
        {
            return ApiProblems.Conflict(NotMeasuredCode, "The cave has no measured passage network.");
        }

        var located = await SurveyModelAccess.LocationOpenAsync(protection, ctx, caveId, ct);
        if (await SpellingAsync(db, network.SurveyModelId, ct) is not { } spelling)
        {
            return ApiProblems.Conflict(NotMeasuredCode, "The cave has no measured passage network.");
        }

        var parameters = KarstAnalysisRules.Complete(request.Kind, request.Parameters);
        if (parameters is { FromStation: { } from, ToStation: { } to })
        {
            // Asked before the names are looked at, so that a refusal says nothing of which exist.
            if (!located)
            {
                return ApiProblems.Forbidden("access.forbidden");
            }

            // A name is given as the drawing shows it or as the rows hold it; what is kept is the row's.
            var storedFrom = await StoredNameAsync(db, spelling, network.SurveyModelId, from, ct);
            var storedTo = await StoredNameAsync(db, spelling, network.SurveyModelId, to, ct);
            if (storedFrom is null || storedTo is null || storedFrom == storedTo)
            {
                return ApiProblems.BadRequest(StationUnknownCode, "The survey has no two stations of those names.");
            }

            parameters = KarstAnalysisRules.Complete(request.Kind, parameters with { FromStation = storedFrom, ToStation = storedTo });
        }

        var stored = parameters.Serialize();
        Task<KarstAnalysis?> SameAsync() => db.KarstAnalyses.AsNoTracking()
            .Where(a => a.SurveyModelId == network.SurveyModelId && a.Kind == request.Kind && a.Parameters == stored)
            .Select(WithoutElements)
            .FirstOrDefaultAsync(ct);
        if (await SameAsync() is { Status: not KarstAnalysisStatus.Failed } existing)
        {
            return TypedResults.Ok(ToDto(existing, ctx, editor, located, spelling));
        }

        var estimate = KarstAnalysisRules.EstimateSeconds(request.Kind, network.NodeCount, parameters);
        if (TooLarge(request.Kind, network.NodeCount, parameters, options.Value))
        {
            return ApiProblems.UnprocessableContent(TooLargeCode, "The passage network is too large for this analysis.");
        }

        if (estimate > KarstAnalysisRules.ConfirmAboveSeconds && !request.Confirmed)
        {
            return ApiProblems.Conflict(
                ConfirmCode, "This analysis takes long; ask for it again with 'confirmed'.", "estimatedSeconds", Math.Round(estimate));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await KarstAnalysisSql.TakeAskLockAsync(db, ctx.UserId, ct);
        var waiting = await db.KarstAnalyses.CountAsync(
            a => a.RequestedByUserId == ctx.UserId
                && (a.Status == KarstAnalysisStatus.Queued || a.Status == KarstAnalysisStatus.Running), ct);
        if (waiting >= MaxWaitingPerAccount)
        {
            return ApiProblems.Conflict(
                TooManyWaitingCode, $"You already have {MaxWaitingPerAccount} analyses waiting.", "limit", MaxWaitingPerAccount);
        }

        // The new run takes the place of the same one that failed, and only now that it is accepted: a
        // request turned away above leaves the reason of the last failure where it was.
        await db.KarstAnalyses
            .Where(a => a.SurveyModelId == network.SurveyModelId && a.Kind == request.Kind && a.Parameters == stored
                && a.Status == KarstAnalysisStatus.Failed)
            .ExecuteDeleteAsync(ct);
        var row = new KarstAnalysis
        {
            SurveyModelId = network.SurveyModelId,
            Kind = request.Kind,
            Parameters = stored,
            RequestedByUserId = ctx.UserId,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.KarstAnalyses.Add(row);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.KarstAnalysisRun,
            Payload = JsonSerializer.Serialize(new KarstAnalysisPayload(row.Id), JsonSerializerOptions.Web),
            RequestedBy = ctx.UserId,
        });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(ct);
            // Somebody asked for the same at the same moment: theirs is the one both get.
            return await SameAsync() is { } theirs
                ? TypedResults.Ok(ToDto(theirs, ctx, editor, located, spelling))
                : ApiProblems.NotFound(NotFoundCode);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // The survey is being read again: its old network has just gone.
            return ApiProblems.Conflict(NotMeasuredCode, "The cave's survey is being read again.");
        }

        return TypedResults.Ok(ToDto(row, ctx, editor, located, spelling));
    }

    private static async Task<Results<Ok<KarstAnalysisDetailsDto>, UnauthorizedHttpResult, ProblemHttpResult>> DetailsAsync(
        Guid caveId,
        Guid analysisId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IAccessService access,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // This draws the survey, so it asks what every other drawing of it asks, and refuses in the same words.
        if (await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct) is null)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        // Of the survey that answers for the cave to this reader, as the list is.
        if (await SurveyTopologySql.ForCaveAsync(db, ctx, caveId, ct) is not { } network
            || await SpellingAsync(db, network.SurveyModelId, ct) is not { } spelling
            || await db.KarstAnalyses.AsNoTracking()
                .Where(a => a.Id == analysisId && a.SurveyModelId == network.SurveyModelId && a.Status == KarstAnalysisStatus.Ready && a.Elements != null)
                .Select(a => new { a.Kind, a.Elements })
                .FirstOrDefaultAsync(ct) is not { } row)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var elements = KarstElements.Deserialize(row.Elements!);
        var stations = (await db.SurveyStations.AsNoTracking()
                .Where(s => s.SurveyModelId == network.SurveyModelId && s.FileStationId != null)
                .Select(s => new { Number = s.FileStationId!.Value, s.Name, s.Position })
                .ToListAsync(ct))
            .GroupBy(s => s.Number)
            .ToDictionary(g => g.Key, g => g.First());
        string Named(string name) => SurveyStationNames.ViewerName(spelling.Format, spelling.RootSurveyName, name);
        KarstStationPairDto? Pair(long from, long to, double? distance) =>
            stations.TryGetValue(from, out var a) && stations.TryGetValue(to, out var b)
                ? new KarstStationPairDto(Named(a.Name), Named(b.Name), distance)
                : null;

        var legs = new List<KarstDrawnLegDto>();
        if (row.Kind != KarstAnalysisKinds.CleanUp)
        {
            foreach (var (leg, value, range) in (elements.Legs ?? []).Zip(elements.LegValues(), elements.LegRanges()))
            {
                if (stations.TryGetValue(leg.From, out var a) && stations.TryGetValue(leg.To, out var b))
                {
                    legs.Add(new KarstDrawnLegDto([[a.Position.X, a.Position.Y], [b.Position.X, b.Position.Y]], value, Named(a.Name), Named(b.Name), range?.Low, range?.High));
                }
            }
        }

        return TypedResults.Ok(new KarstAnalysisDetailsDto(
            row.Kind,
            legs,
            [.. (elements.WallShots ?? []).Select(w => Pair(w.From, w.To, null)).OfType<KarstStationPairDto>()],
            [.. (elements.Joints ?? []).Select(j => Pair(j.From, j.To, j.DistanceM)).OfType<KarstStationPairDto>()],
            [.. (elements.Loops ?? []).Select(l => Pair(l.From, l.To, l.DistanceM)).OfType<KarstStationPairDto>()]));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid caveId,
        Guid analysisId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IAccessService access,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await SurveyModelAccess.ShapeReadableCaveAsync(db, access, ctx, caveId, ct) is not { } cave)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        var row = await db.KarstAnalyses.AsNoTracking()
            .Where(a => a.Id == analysisId && db.SurveyModels.Any(m => m.Id == a.SurveyModelId && m.CaveFeatureId == caveId))
            .Select(WithoutElements)
            .FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!MayDelete(row, ctx, await SurveyModelAccess.WritableAsync(access, ctx, cave, ct)))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        await db.KarstAnalyses.Where(a => a.Id == analysisId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    private static bool TooLarge(string kind, int stations, KarstAnalysisParameters parameters, KarstnetOptions options) =>
        KarstAnalysisRules.TooLarge(kind, stations, parameters, options.JobTimeout.TotalSeconds, options.MaxStations);

    private static bool MayRun(KarstAnalysisSettings settings, AccessContext ctx, bool editor) => settings.RunBy switch
    {
        KarstAnalysisRunBy.CaveReaders => true,
        KarstAnalysisRunBy.CaveEditors => editor,
        _ => ctx.IsFullAdmin,
    };

    private static bool MayDelete(KarstAnalysis row, AccessContext ctx, bool editor) =>
        editor || ctx.IsFullAdmin || row.RequestedByUserId == ctx.UserId;

    /// <summary>
    /// A row without its answer leg by leg, which is as large as the survey and which nothing but the
    /// details route reads.
    /// </summary>
    private static readonly Expression<Func<KarstAnalysis, KarstAnalysis>> WithoutElements = a => new KarstAnalysis
    {
        Id = a.Id,
        SurveyModelId = a.SurveyModelId,
        Kind = a.Kind,
        Parameters = a.Parameters,
        Status = a.Status,
        RequestedByUserId = a.RequestedByUserId,
        ProcessingJobId = a.ProcessingJobId,
        FailureCode = a.FailureCode,
        Result = a.Result,
        KarstnetVersion = a.KarstnetVersion,
        CreatedAt = a.CreatedAt,
        ComputedAt = a.ComputedAt,
    };

    /// <summary>What the station names of one survey are translated by.</summary>
    private sealed record Spelling(SurveyModelFormat Format, string? RootSurveyName);

    private static Task<Spelling?> SpellingAsync(SilexGisDbContext db, Guid surveyModelId, CancellationToken ct) =>
        db.SurveyModels.AsNoTracking().Where(m => m.Id == surveyModelId)
            .Select(m => new Spelling(m.Format, m.RootSurveyName))
            .FirstOrDefaultAsync(ct);

    private static async Task<string?> StoredNameAsync(
        SilexGisDbContext db, Spelling spelling, Guid surveyModelId, string given, CancellationToken ct)
    {
        var readings = SurveyStationNames.StoredCandidates(spelling.Format, spelling.RootSurveyName, given.Trim()).ToList();
        var held = await db.SurveyStations
            .Where(s => s.SurveyModelId == surveyModelId && readings.Contains(s.Name))
            .Select(s => s.Name)
            .ToListAsync(ct);
        return readings.Find(held.Contains);
    }

    private static KarstAnalysisDto ToDto(KarstAnalysis row, AccessContext ctx, bool editor, bool located, Spelling? spelling)
    {
        var parameters = KarstAnalysisParameters.Deserialize(row.Parameters);
        string? Shown(string? name) => name is null || !located ? null
            : spelling is null ? name
            : SurveyStationNames.ViewerName(spelling.Format, spelling.RootSurveyName, name);
        return new KarstAnalysisDto(
            row.Id,
            row.Kind,
            parameters with { FromStation = Shown(parameters.FromStation), ToStation = Shown(parameters.ToStation) },
            row.Status,
            row.FailureCode,
            row.Result is null ? null : JsonSerializer.Deserialize<KarstAnalysisResult>(row.Result, JsonSerializerOptions.Web),
            row.KarstnetVersion,
            row.RequestedByUserId == ctx.UserId,
            MayDelete(row, ctx, editor),
            located && row.Status == KarstAnalysisStatus.Ready && KarstAnalysisKinds.HasElements(row.Kind),
            row.CreatedAt,
            row.ComputedAt);
    }
}
