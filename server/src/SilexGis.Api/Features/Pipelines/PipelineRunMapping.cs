// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// What the caller may do with a project's builds now: whether they may change it, whether a build
/// of it is under way, which of its builds is the latest — the only one that can be run again — and
/// what a build must match to be run again: the branch the project builds now, and the last change
/// of its address or branch.
/// </summary>
internal readonly record struct RunActions(
    bool Writable, bool ProjectBusy, Guid? LatestRunId, string? CurrentRef, DateTimeOffset? SourceChangedAt);

/// <summary>
/// A build and its steps as the API answers them, with what the caller may do with it now.
/// </summary>
/// <remarks>
/// Nothing a step or a tool wrote in its own words reaches a DTO: error messages are the fixed
/// sentence for their code, progress messages are SilexGIS's own stage words, and problems are
/// sentences SilexGIS wrote from a code and a key name. The plan's JSON, reuse keys, input hashes,
/// store paths and artefacts are never answered.
/// </remarks>
internal static class PipelineRunMapping
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What the caller, who sees <paramref name="cave"/>, may do with the builds of project <paramref name="projectId"/>.</summary>
    public static async Task<RunActions> MayActAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Feature cave, Guid projectId, CancellationToken ct)
    {
        var source = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Branch, p.SourceChangedAt })
            .FirstOrDefaultAsync(ct);
        return new(
            await PipelineAccess.MayChangeAsync(access, ctx, cave, ct),
            await PipelineBuilds.BusyAsync(db, projectId, ct),
            await PipelineBuilds.LatestRunIdAsync(db, projectId, ct),
            source is null ? null : GitRemote.RefOf(source.Branch),
            source?.SourceChangedAt);
    }

    /// <summary>Runs, each with its steps read from the database.</summary>
    public static async Task<IReadOnlyList<PipelineRunDto>> ToDtosAsync(
        SilexGisDbContext db, IReadOnlyList<PipelineRun> runs, RunActions actions, CancellationToken ct)
    {
        var runIds = runs.Select(r => r.Id).ToList();
        var steps = (await db.PipelineStepRuns.AsNoTracking()
                .Where(s => runIds.Contains(s.PipelineRunId))
                .ToListAsync(ct))
            .ToLookup(s => s.PipelineRunId);
        return [.. runs.Select(r => ToDto(r, [.. steps[r.Id]], actions))];
    }

    /// <summary>A run just queued by the caller, who may change its project, with the steps queued with it.</summary>
    public static PipelineRunDto Queued(SilexGisDbContext db, PipelineRun run) =>
        ToDto(
            run,
            [.. db.ChangeTracker.Entries<PipelineStepRun>().Select(e => e.Entity).Where(s => s.PipelineRunId == run.Id)],
            new RunActions(Writable: true, ProjectBusy: true, LatestRunId: run.Id, CurrentRef: run.Ref, SourceChangedAt: null));

    public static PipelineRunDto ToDto(PipelineRun run, IReadOnlyCollection<PipelineStepRun> steps, RunActions actions)
    {
        var plan = run.Plan is null ? null : RunPlan.Parse(run.Plan);
        var ended = PipelineStates.IsTerminal(run.Status);
        var superseded = actions.LatestRunId is { } latest && latest != run.Id;
        return new PipelineRunDto(
            run.Id,
            run.Trigger,
            run.Ref,
            run.CommitSha,
            run.Status,
            run.ErrorCode,
            run.ErrorMessage,
            run.SurveyUploadId,
            run.PlanSchema,
            run.CreatedAt,
            run.StartedAt,
            run.FinishedAt,
            [.. steps.OrderBy(s => s.Position).Select(ToDto)],
            run.DefinitionSource,
            plan?.Run.Template,
            run.CancelRequestedAt is not null,
            run.RetryOfRunId,
            run.RetryFromStep,
            ProblemsOf(run),
            [.. (plan?.Warnings ?? []).Select(w => new PipelineWarningDto(w.Code, w.Message)), .. StepWarnings(steps)],
            // Asking twice changes nothing, so a build already asked to stop is not offered the button again.
            CanCancel: actions.Writable && !ended && run.CancelRequestedAt is null,
            // Running an older build again would build an older commit after a newer one, and its
            // version would become the survey's newest: only the latest build is offered.
            CanRetry: actions.Writable && ended && !actions.ProjectBusy && !superseded
                && Retryable(run, steps, actions.CurrentRef, actions.SourceChangedAt),
            Superseded: superseded);
    }

    /// <summary>
    /// Whether an ended run can be run again at all: it built the branch the project builds now,
    /// from the address it builds now, and its plan is of the format that is executed, or it never
    /// got one because its fetch failed or was stopped. A run of the first plan format, and one whose
    /// definition could not be planned, are built again rather than run again.
    /// </summary>
    /// <param name="run">The ended run.</param>
    /// <param name="steps">Its steps.</param>
    /// <param name="currentRef">The ref of the branch the project builds now; null when the project is gone.</param>
    /// <param name="sourceChangedAt">When the project's address or branch last changed; null when never.</param>
    public static bool Retryable(PipelineRun run, IEnumerable<PipelineStepRun> steps, string? currentRef, DateTimeOffset? sourceChangedAt) =>
        // A run again builds the stored snapshot of the commit the run built, which is the old
        // repository's after an edit of the address, under the branch the project names now.
        string.Equals(run.Ref, currentRef, StringComparison.Ordinal)
        && (sourceChangedAt is null || run.CreatedAt >= sourceChangedAt)
        && (run.PlanSchema == RunPlan.CurrentSchema
            || (run.Plan is null && steps.Any(s => s.StepId == PipelineEngine.FetchStepId && s.Status is PipelineStatus.Failed or PipelineStatus.Cancelled)));

    private static PipelineStepDto ToDto(PipelineStepRun s) => new(
        s.StepId,
        s.StepType,
        s.Position,
        s.Status,
        s.Attempt,
        s.ToolVersion,
        s.ErrorCode,
        s.StartedAt,
        s.FinishedAt,
        s.Placement,
        s.DependsOn,
        s.TargetId,
        s.Reused,
        s.Cancellable,
        s.ErrorMessage,
        s.ProgressFraction,
        s.ProgressMessage,
        s.LogBytes,
        s.LogTruncated);

    /// <summary>
    /// What a step that succeeded says the reader should know: a compile that wrote the survey's
    /// model and stopped before writing everything asked for, once however many targets did.
    /// </summary>
    private static IEnumerable<PipelineWarningDto> StepWarnings(IReadOnlyCollection<PipelineStepRun> steps)
    {
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps.Where(s => s.Status == PipelineStatus.Succeeded && s.ResultData is not null).OrderBy(s => s.Position))
        {
            string? code;
            try
            {
                using var data = JsonDocument.Parse(step.ResultData!);
                code = data.RootElement.ValueKind == JsonValueKind.Object
                    && data.RootElement.TryGetProperty("warning", out var warning) && warning.ValueKind == JsonValueKind.String
                    ? warning.GetString()
                    : null;
            }
            catch (JsonException)
            {
                continue;
            }

            if (code == PipelinePlanner.OutputsMissingWarning && said.Add(code))
            {
                yield return new PipelineWarningDto(code, SurveyPipelineNotes.OutputsMissing);
            }
        }
    }

    private static IReadOnlyList<PipelineProblemDto> ProblemsOf(PipelineRun run)
    {
        if (run.Problems is null)
        {
            return [];
        }

        try
        {
            var problems = JsonSerializer.Deserialize<List<PipelineProblem>>(run.Problems, Json) ?? [];
            return [.. problems.Where(p => p?.Code is not null).Select(p => new PipelineProblemDto(p.Code, p.Message ?? "", p.Line, p.Column))];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
