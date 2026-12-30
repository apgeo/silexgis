// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Shell;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>
/// The application's plan source: the definition a run is built by — the commit's pipeline file
/// when the fetch found one, else the project's own settings, which are a document of the file's
/// own schema — checked, resolved against the shipped templates and the one of the installation's
/// it names, and handed to the planner with whether, and how, the build can be compiled now.
/// </summary>
/// <remarks>
/// One path, two sources: the project's stored settings go through the same validation and the
/// same templates as a file. The file wins whole — when the commit has one, the project's stored
/// settings are not used, and nothing of the two is merged. The file is read from the
/// artefact store, as the fetch stored it from the pinned commit, never from a working tree.
/// </remarks>
public sealed class PipelineDefinitionReader(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    PipelineTemplateStore templates,
    StepRouter router,
    IOptions<SurveyCompilerOptions> compilerOptions,
    IOptions<SurveyUploadOptions> uploadOptions,
    IOptions<PipelineOptions> options,
    IAppSettingsService settings,
    ShellGate shell,
    ILogger<PipelineDefinitionReader> logger) : IRunPlanSource
{
    /// <summary>The port the fetch stores a commit's pipeline file on.</summary>
    public const string DefinitionPort = "definition";

    public async Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct)
    {
        if (run.CommitSha is null)
        {
            return Refused(PipelineFailureSentences.PlanInvalid, "The fetch did not say which commit it read.");
        }

        var file = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == fetch.Id && a.Port == DefinitionPort)
            .Select(a => new { a.Sha256, a.SizeBytes })
            .FirstOrDefaultAsync(ct);

        PipelineFileResult checkedDefinition;
        PipelineDefinitionSource source;
        if (file is not null)
        {
            source = PipelineDefinitionSource.Repository;
            byte[] bytes;
            try
            {
                bytes = await ReadStoredAsync(store, file.Sha256, file.SizeBytes, ct);
            }
            catch (PipelineStoreException e)
            {
                logger.LogWarning("Pipeline run {RunId}: the stored pipeline file could not be read: {Reason}", run.Id, e.Message);
                return Refused(e.Code, PipelineFailureSentences.For(e.Code));
            }

            var read = PipelineYamlReader.Read(bytes);
            if (read.Problem is { } problem)
            {
                return new PlannerResult(null, [problem]);
            }

            checkedDefinition = PipelineFileValidator.Validate(
                read.Root!, read.Positions, read.PlainScalars, await templates.CatalogueForAsync(read.Root!, ct), templates.Limits);
        }
        else
        {
            source = PipelineDefinitionSource.Project;
            checkedDefinition = JsonNode.Parse(project.Definition) is JsonObject stored
                ? PipelineFileValidator.Validate(stored, null, null, await templates.CatalogueForAsync(stored, ct), templates.Limits)
                : new PipelineFileResult(null, []);

            // The settings are edited through the project's form, not written as a file: whatever
            // is wrong with them, the run says the settings could not be read, and the details follow.
            if (checkedDefinition.Definition is null)
            {
                return new PlannerResult(
                    null,
                    [new PipelineProblem(PipelineDefinition.InvalidCode, PipelineFailureSentences.For(PipelineDefinition.InvalidCode)),
                     .. checkedDefinition.Problems.Take(PipelineFile.MaxProblems - 1)]);
            }
        }

        if (checkedDefinition.Definition is not { } definition)
        {
            return new PlannerResult(null, checkedDefinition.Problems);
        }

        // A join removed while its trial was fetched leaves nothing to put into the commit; built
        // without it, the trial would show the project as it is and be taken for the joined one.
        if (run.JoinTrial && (run.JoinId is null || run.JoinChangeSet is null))
        {
            return Refused(PipelineFailureSentences.JoinGone, PipelineFailureSentences.For(PipelineFailureSentences.JoinGone));
        }

        var uploads = uploadOptions.Value;
        var builds = await settings.GetRepositoryBuildsAsync(ct);
        var compile = await router.CompileStateAsync(project.Id, ct);
        var planned = PipelinePlanner.Plan(new PlannerInput(
            run.Id,
            project.Id,
            run.Ref,
            run.CommitSha,
            run.CommitTime,
            FetchParameters(run, fetch),
            [.. definition.Targets.Select(t => t.ToPlannerTarget())],
            definition.Hash(),
            source,
            definition.Template,
            options.Value.DefaultScale,
            uploads.DefaultOutputList(),
            uploads.AlwaysOutputList(),
            new CompilerState(compile.Available, compile.Confined, (int)compilerOptions.Value.Timeout.TotalSeconds, compile.Warning),
            run.RetryOfRunId,
            run.RetryFromStep,
            EveryCommit: builds.CompileEveryCommit,
            TrialScale: run.TrialScale,
            JoinId: run.JoinTrial ? run.JoinId : null,
            JoinChangeSet: run.JoinTrial ? run.JoinChangeSet : null)
        {
            Checks = definition.Checks,
            Steps = definition.Steps,
            Stages = definition.Stages,
        });

        // Commands are refused before anything is compiled for them. Asked of the plan and not of the
        // definition: a trial and a build without a compiler run none.
        if (planned.Plan?.Steps.Any(s => s.Type == PipelineSteps.RunShell) == true
            && await shell.RefusalAsync(run, (definition.Steps ?? []).Select(s => s.Command?.Image).OfType<string>(), ct) is { } refusal)
        {
            return Refused(refusal, PipelineFailureSentences.For(refusal));
        }

        // The addresses and the scans the definition names go beside the plan, not into it: whom a
        // build is told to, and what its survey is held against, are no parameter of anything built.
        return planned with
        {
            Wiring = new LinkEventWiring(definition.AfterBuild, definition.AfterPublish, [], []),
            Scans = definition.Scans,
        };
    }

    /// <summary>
    /// The stored pipeline file, read whole and checked against the row that names it: its size and
    /// its hash. A blob that is gone, or not what the row says, is a store failure, not a file problem.
    /// </summary>
    /// <remarks>
    /// The size is checked against the one cap the fetch stores under before anything is allocated.
    /// A blob is not looked for before it is opened: one taken away in between would fail the open
    /// all the same, so the open's failure is the answer, whenever it happens.
    /// </remarks>
    public static async Task<byte[]> ReadStoredAsync(PipelineArtefactStore store, string sha256, long sizeBytes, CancellationToken ct)
    {
        if (sizeBytes is < 0 or > PipelineFile.MaxBytes)
        {
            throw new PipelineStoreException(PipelineFailureSentences.ArtefactMismatch, "The stored pipeline file's row names a size no pipeline file has.");
        }

        var buffer = new byte[sizeBytes + 1];
        var length = 0;
        try
        {
            await using var stream = store.OpenRead(sha256);
            int count;
            while (length < buffer.Length && (count = await stream.ReadAsync(buffer.AsMemory(length), ct)) > 0)
            {
                length += count;
            }
        }
        catch (IOException e)
        {
            throw new PipelineStoreException(PipelineFailureSentences.InputMissing, $"The stored pipeline file could not be read: {e.GetType().Name}.");
        }

        if (length != sizeBytes || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, length))), sha256, StringComparison.Ordinal))
        {
            throw new PipelineStoreException(PipelineFailureSentences.ArtefactMismatch, "The stored pipeline file is not what its row says.");
        }

        return buffer[..length];
    }

    /// <summary>The parameters the fetch was started with: the run's ref and the commit it asked for, if any.</summary>
    private static JsonElement FetchParameters(PipelineRun run, PipelineStepRun fetch)
    {
        string? asked = null;
        if (fetch.ResultData is { } data)
        {
            using var document = JsonDocument.Parse(data);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("requested", out var requested)
                && requested.ValueKind == JsonValueKind.String)
            {
                asked = requested.GetString();
            }
        }

        return JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = run.Ref, ["commit"] = asked });
    }

    private static PlannerResult Refused(string code, string message) => new(null, [new PipelineProblem(code, message)]);
}
