// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// What the caller may do with a project's builds now: whether they may stop one, whether they
/// may start one — which is also what keeping an ended one from the clean-ups needs, a kept build
/// standing for the repository as a build does — whether a build of it is under way, which of its builds is the latest — the only
/// one that can be run again — and what a build must match to be run again: the branch the
/// project builds now, and the last change of its address or branch.
/// </summary>
/// <param name="MayEdit">Whether the caller may change the link's settings: what taking a trial's scale for good changes.</param>
internal readonly record struct RunActions(
    bool MayCancel, bool MayRetry, bool MayKeep, bool ProjectBusy, Guid? LatestRunId, string? CurrentRef, DateTimeOffset? SourceChangedAt,
    bool MayEdit = false);

/// <summary>
/// A build and its steps as the API answers them, with what the caller may do with it now.
/// </summary>
/// <remarks>
/// Nothing a step or a tool wrote in its own words reaches a DTO: error messages are the fixed
/// sentence for their code, progress messages are SilexGIS's own stage words, and problems are
/// sentences SilexGIS wrote from a code and a key name. The plan's JSON, reuse keys, input hashes
/// and store paths are never answered; a build's files are listed by a route of their own, which
/// decides on each kind (<see cref="PipelineArtefactAccess"/>).
/// </remarks>
internal static class PipelineRunMapping
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What the caller, who holds <paramref name="rights"/> on project <paramref name="projectId"/>, may do with its builds.</summary>
    public static async Task<RunActions> MayActAsync(
        SilexGisDbContext db, PipelineProjectRights rights, Guid projectId, CancellationToken ct)
    {
        var source = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Branch, p.SourceChangedAt })
            .FirstOrDefaultAsync(ct);
        return new(
            rights.Operate,
            rights.Build,
            rights.Build,
            await PipelineBuilds.BusyAsync(db, projectId, ct),
            await PipelineBuilds.LatestRunIdAsync(db, projectId, ct),
            source is null ? null : GitRemote.RefOf(source.Branch),
            source?.SourceChangedAt,
            rights.Edit);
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
        var releaseIds = runs.Select(r => r.ReleaseId).OfType<Guid>().Distinct().ToList();
        var numbers = await db.PipelineReleases.AsNoTracking()
            .Where(r => releaseIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Number, ct);
        return [.. runs.Select(r => ToDto(r, [.. steps[r.Id]], actions) with
        {
            ReleaseNumber = r.ReleaseId is { } release && numbers.TryGetValue(release, out var number) ? number : null,
            // Its release step stood in for by an earlier one: the build ended with a release it did not record.
            ReleaseUnchanged = r.ReleaseId is not null
                && steps[r.Id].Any(s => s.StepId == PipelinePlanner.ReleaseStepId && s.Reused && s.Status == PipelineStatus.Succeeded),
        })];
    }

    /// <summary>A run just queued by the caller, who may build its project and so stop it, with the steps queued with it.</summary>
    public static PipelineRunDto Queued(SilexGisDbContext db, PipelineRun run) =>
        ToDto(
            run,
            [.. db.ChangeTracker.Entries<PipelineStepRun>().Select(e => e.Entity).Where(s => s.PipelineRunId == run.Id)],
            new RunActions(MayCancel: true, MayRetry: true, MayKeep: true, ProjectBusy: true, LatestRunId: run.Id, CurrentRef: run.Ref, SourceChangedAt: null));

    public static PipelineRunDto ToDto(PipelineRun run, IReadOnlyCollection<PipelineStepRun> steps, RunActions actions)
    {
        var plan = run.Plan is null ? null : RunPlan.Parse(run.Plan);
        var ended = PipelineStates.IsTerminal(run.Status);
        var scaleTrial = run.TrialScale is not null;
        // A trial is never the latest build, and never stands in the way of the one that is.
        var superseded = !run.IsTrial && actions.LatestRunId is { } latest && latest != run.Id;
        var tooLarge = MapTooLargeOf(steps);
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
            [.. (plan?.Warnings ?? []).Select(w => new PipelineWarningDto(w.Code, w.Message)),
             .. PipelineRunNotes.For(steps).Select(n => new PipelineWarningDto(n.Code, n.Message))],
            // Asking twice changes nothing, so a build already asked to stop is not offered the button again.
            CanCancel: actions.MayCancel && !ended && run.CancelRequestedAt is null,
            // Running an older build again would build an older commit after a newer one, and its
            // release would become the link's newest: only the latest build is offered.
            CanRetry: actions.MayRetry && ended && !actions.ProjectBusy && !superseded
                && Retryable(run, steps, actions.CurrentRef, actions.SourceChangedAt),
            Superseded: superseded,
            KeptAt: run.KeptAt,
            KeptNote: run.KeptNote,
            // The trial build of a join goes with the join, whatever else is kept.
            CanKeep: actions.MayKeep && ended && !run.JoinTrial,
            TrialScale: run.TrialScale,
            MapTooLarge: tooLarge is null ? null : ToDto(tooLarge),
            // A smaller scale is tried on the commit this build built, from its stored snapshot: so
            // only while that is still the repository the link builds, as for running a build again.
            CanTryScale: !run.JoinTrial && tooLarge is { NoScaleFits: false } && actions.MayRetry && ended && !actions.ProjectBusy
                && run.CommitSha is not null && run.PlanSchema == RunPlan.CurrentSchema
                && SameSource(run, actions.CurrentRef, actions.SourceChangedAt),
            CanUseScale: scaleTrial && run.Status == PipelineStatus.Succeeded && tooLarge is null && actions.MayEdit,
            JoinTrial: run.JoinTrial,
            Checks: PipelineCheckResultDto.Of(steps
                .Where(s => s.StepId == PipelinePlanner.ChecksStepId && s.Status == PipelineStatus.Succeeded)
                .SelectMany(s => CheckReport.OfResultData(s.ResultData))));
    }

    /// <summary>What the build's compile says of a map too large for its page; null when it drew every map, or has not compiled.</summary>
    internal static MapTooLarge? MapTooLargeOf(IEnumerable<PipelineStepRun> steps)
    {
        foreach (var step in steps.Where(s => s.Status == PipelineStatus.Succeeded && s.StepId.StartsWith(PipelinePlanner.CompileStepPrefix, StringComparison.Ordinal)))
        {
            if (step.ResultData is null)
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(step.ResultData);
                if (TrialScales.Read(document.RootElement) is { } found)
                {
                    return found;
                }
            }
            catch (JsonException)
            {
                // Read tolerantly, as every stored result is: a result that is not JSON says nothing.
            }
        }

        return null;
    }

    private static PipelineMapTooLargeDto ToDto(MapTooLarge found) => new(
        found.DrawnAt,
        found.Extent is null ? null : Math.Round(TrialScales.PageLongestM(found.Extent, found.DrawnAt), 1),
        found.MaximalScale,
        [.. TrialScales.Propose(found.DrawnAt, found.Extent, found.MaximalScale).Select(p => new PipelineScaleProposalDto(
            p.Scale,
            p.WidthM is { } width ? Math.Round(width, 2) : null,
            p.HeightM is { } height ? Math.Round(height, 2) : null))],
        found.NoScaleFits);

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
        // A trial is tried again — at a scale chosen again, with a join checked again — never run again as it was.
        !run.IsTrial
        && SameSource(run, currentRef, sourceChangedAt)
        && (run.PlanSchema == RunPlan.CurrentSchema
            || (run.Plan is null && steps.Any(s => s.StepId == PipelineEngine.FetchStepId && s.Status is PipelineStatus.Failed or PipelineStatus.Cancelled)));

    /// <summary>
    /// Whether a build was of the repository and branch the link builds now: a run again, or a
    /// trial, builds the stored snapshot of the commit the run built, which is the old repository's
    /// after an edit of the address, under the branch the project names now.
    /// </summary>
    public static bool SameSource(PipelineRun run, string? currentRef, DateTimeOffset? sourceChangedAt) =>
        string.Equals(run.Ref, currentRef, StringComparison.Ordinal)
        && (sourceChangedAt is null || run.CreatedAt >= sourceChangedAt);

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
        s.LogTruncated,
        s.ProgressCode is { } code && StepProgressCodes.IsKnown(code) ? code : null,
        ResourcesOf(s.Resources),
        WorkerStepName.NameOf(s.Worker));

    /// <summary>
    /// A step's stored resources as the API answers them, read tolerantly: a document that names the
    /// summary's schema is the summary; one with <c>wallSeconds</c> is what the first engine stored,
    /// the runner's clock and the stored bytes; anything else, or a member of an unexpected shape,
    /// answers nothing rather than failing the build's answer.
    /// </summary>
    internal static PipelineStepResourcesDto? ResourcesOf(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (Text(root, "schema") == StepContract.ResourcesSchema)
            {
                var source = Text(root, "source");
                if (source is null || !StepResourceSummary.Sources.Contains(source))
                {
                    return null;
                }

                var user = Whole(root, "userMs");
                var sys = Whole(root, "sysMs");
                var killedBy = Text(root, "killedBy");
                var mechanism = root.TryGetProperty("confinement", out var confinement) && confinement.ValueKind == JsonValueKind.Object
                    ? Text(confinement, "mechanism")
                    : null;
                return new PipelineStepResourcesDto(
                    source,
                    Whole(root, "wallMs"),
                    user is null && sys is null ? null : (user ?? 0) + (sys ?? 0),
                    Whole(root, "maxRssKiB") is { } kib && kib <= long.MaxValue / 1024 ? kib * 1024 : null,
                    Whole(root, "outputBytes"),
                    killedBy is not null && StepResourceSummary.KilledByReasons.Contains(killedBy) ? killedBy : null,
                    mechanism is not null && StepConfinement.Mechanisms.Contains(mechanism) ? mechanism : null);
            }

            if (root.TryGetProperty("wallSeconds", out var wall) && wall.ValueKind == JsonValueKind.Number
                && wall.TryGetDouble(out var seconds) && seconds is >= 0 and < 1e12)
            {
                return new PipelineStepResourcesDto(
                    StepResourceSummary.SourceRunner, (long)Math.Round(seconds * 1000), null, null, Whole(root, "outputBytes"), null, null);
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Whole(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 0
            ? number
            : null;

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
