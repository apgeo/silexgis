// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>One of a link's named stages and the release on it.</summary>
/// <param name="Id">The stage's name in the pipeline file.</param>
/// <param name="Title">What the newest release's definition calls it; null for its name.</param>
/// <param name="InDefinition">The newest release's definition still has it.</param>
/// <param name="ReleaseNumber">
/// The release on it; null when none was ever put there, or when the one there covers a cave the
/// caller may not place.
/// </param>
/// <param name="MovedAt">When it was put there.</param>
/// <param name="MovedBy">Who put it there, while that account exists.</param>
public sealed record PipelineStageDto(
    string Id, string? Title, bool InDefinition, int? ReleaseNumber, DateTimeOffset? MovedAt, PipelineOwnerDto? MovedBy);

/// <summary>One stage of a release's own definition, and whether the release is or could be on it.</summary>
/// <param name="Id">The stage's name.</param>
/// <param name="Title">What the definition calls it; null for its name.</param>
/// <param name="Here">The stage points at this release now.</param>
/// <param name="Been">The release was put there at some time.</param>
/// <param name="MayMove">The caller may put it there now.</param>
/// <param name="Refusal">What keeps it away, whoever asks: <c>pipeline_stage.stage_needed</c> or <c>pipeline_stage.checks_needed</c>.</param>
/// <param name="Missing">For <c>stage_needed</c>, the stages it must have been on.</param>
public sealed record ReleaseStageDto(
    string Id, string? Title, bool Here, bool Been, bool MayMove, string? Refusal, IReadOnlyList<string> Missing);

/// <summary>Puts a release on a stage.</summary>
/// <param name="Release">The release's number.</param>
public sealed record PipelineStageMoveRequest(int Release);

public sealed class PipelineStageMoveRequestValidator : AbstractValidator<PipelineStageMoveRequest>
{
    public PipelineStageMoveRequestValidator() =>
        RuleFor(x => x.Release).GreaterThanOrEqualTo(1).WithMessage("Give the number of the release.");
}

/// <summary>
/// A link's named stages: which release is on each, and putting one there.
/// </summary>
/// <remarks>
/// <para>
/// Putting a release on a stage records who did it and when, and changes nothing a cave shows. Who
/// may is said by the stage in the release's own definition — whoever may publish the link's
/// releases, or whoever may start its builds — and asked of the link's rights as any other request
/// is. The conditions the definition puts on publishing are asked in addition to the right to
/// publish, by the publishing routes themselves.
/// </para>
/// <para>
/// A release automatic publishing left waiting for a stage is tried again once it is there.
/// </para>
/// </remarks>
internal static class PipelineStageEndpoints
{
    internal static RouteGroupBuilder MapPipelineStageEndpoints(this RouteGroupBuilder api)
    {
        var link = api.MapGroup("/pipeline-projects/{projectId:guid}/stages")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        link.MapGet("", ListAsync)
            .WithName("listPipelineStages")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The named stages of a linked repository and the release on each. Stages come from the pipeline file; what is published is not one of them.");
        link.MapPost("/{stage}/moves", MoveAsync)
            .WithName("movePipelineRelease")
            .WithValidation<PipelineStageMoveRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Puts a release on a stage of its own definition. Publishes nothing. Refused with 409 when the stage asks for something the release does not have: pipeline_stage.stage_needed with the stages, or pipeline_stage.checks_needed.");
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineStageDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid projectId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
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
            : TypedResults.Ok(await StagesAsync(db, access, protection, ctx, await userAccessor.GetAsync(ct), link.Value!, ct));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineStageDto>>, UnauthorizedHttpResult, ProblemHttpResult>> MoveAsync(
        Guid projectId,
        string stage,
        PipelineStageMoveRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineArtefactAccess.SeeReleaseAsync(db, access, protection, ctx, projectId, request.Release, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (stage == StageRules.Live)
        {
            return ApiProblems.Conflict(StageRules.LivePublished, "A release is published, not moved there.");
        }

        var release = found.Value!;
        var rule = StageRules.Read(release.Stages).FirstOrDefault(s => s.Id == stage);
        if (rule is null)
        {
            return ApiProblems.NotFound(StageRules.Unknown);
        }

        var link = await PipelineAccess.ProjectAsync(
            db, access, protection, ctx, projectId, rule.Who == StageRules.WhoBuild ? PipelineRight.Build : PipelineRight.Publish, ct);
        if (link.Problem is { } forbidden)
        {
            return forbidden;
        }

        // Under the link's lock, so two people who move at once are answered one after the other.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PipelineStoreSql.LockProjectAsync(db, projectId, ct);
            if (StageRules.Refusal(rule, release.Checks, await ReleaseStages.BeenAsync(db, release.Id, ct)) is { } refusal)
            {
                return ApiProblems.Conflict(refusal.Code, refusal.Detail, "stages", refusal.Stages);
            }

            if ((await ReleaseStages.NewestMovesAsync(db, projectId, ct)).GetValueOrDefault(stage)?.PipelineReleaseId == release.Id)
            {
                return ApiProblems.Conflict(StageRules.AlreadyThere, "This release is there already.");
            }

            db.PipelineStageMoves.Add(new PipelineStageMove
            {
                PipelineProjectId = projectId,
                CaveFeatureId = link.Value!.CaveFeatureId,
                Name = stage,
                PipelineReleaseId = release.Id,
                MovedBy = ctx.UserId,
            });
            await ReleaseFollowUps.QueueReleaseAsync(db, release.Id, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return TypedResults.Ok(await StagesAsync(db, access, protection, ctx, await userAccessor.GetAsync(ct), link.Value!, ct));
    }

    /// <summary>The stages of the newest release the caller may open, then any other a release was once put on.</summary>
    private static async Task<IReadOnlyList<PipelineStageDto>> StagesAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, UserContext? user,
        PipelineProject project, CancellationToken ct)
    {
        var releases = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == project.Id)
            .OrderByDescending(r => r.Number)
            .Select(r => new { r.Id, r.Number, r.Stages, r.CoveredCaves })
            .ToListAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        var open = await floor.OpenAsync(releases, r => r.CoveredCaves, ct);
        var rules = open.Count == 0 ? [] : StageRules.Read(open[0].Stages).Where(s => s.Id != StageRules.Live).ToList();
        var numbers = open.ToDictionary(r => r.Id, r => r.Number);

        // A stage whose release the caller may not open shows no release, and one no longer in the
        // definition is then not named at all.
        var moves = (await ReleaseStages.NewestMovesAsync(db, project.Id, ct))
            .Where(m => numbers.ContainsKey(m.Value.PipelineReleaseId))
            .ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal);
        var labels = await ProfileDirectory.ResolveLabelsAsync(db, user, moves.Values.Select(m => m.MovedBy).OfType<Guid>().Distinct(), ct);

        PipelineStageDto Of(string id, string? title, bool inDefinition) => moves.TryGetValue(id, out var move)
            ? new PipelineStageDto(
                id,
                title,
                inDefinition,
                numbers[move.PipelineReleaseId],
                move.CreatedAt,
                move.MovedBy is { } by ? new PipelineOwnerDto(by, labels.GetValueOrDefault(by) ?? string.Empty) : null)
            : new PipelineStageDto(id, title, inDefinition, null, null, null);
        return
        [
            .. rules.Select(r => Of(r.Id, r.Title, true)),
            .. moves.Keys.Where(id => rules.All(r => r.Id != id)).Order(StringComparer.Ordinal).Select(id => Of(id, null, false)),
        ];
    }

    /// <summary>What a release's own stages say of it, for a caller with <paramref name="rights"/> on its link.</summary>
    internal static IReadOnlyList<ReleaseStageDto> Of(
        PipelineRelease release,
        IReadOnlySet<string> been,
        IReadOnlyDictionary<string, PipelineStageMove> points,
        PipelineProjectRights rights) =>
        [.. StageRules.Read(release.Stages).Where(s => s.Id != StageRules.Live).Select(rule =>
        {
            var here = points.GetValueOrDefault(rule.Id)?.PipelineReleaseId == release.Id;
            var refusal = StageRules.Refusal(rule, release.Checks, been);
            var may = rule.Who == StageRules.WhoBuild ? rights.Build : rights.Publish;
            return new ReleaseStageDto(
                rule.Id, rule.Title, here, been.Contains(rule.Id), may && !here && refusal is null, refusal?.Code, refusal?.Stages ?? []);
        })];
}
