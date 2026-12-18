// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>git.fetch@2</c>: the commit a run builds as one tar of its files, and the commit's pipeline
/// file beside it when it has one.
/// </summary>
/// <remarks>
/// <para>
/// The commit is the one the run asked for, or the branch's head when it asked for none. A commit
/// this project has fetched before and whose snapshot is still stored is not fetched again: the
/// stored snapshot is named instead, so a build of an unchanged commit gives the compile the same
/// input and the compile's earlier result stands. A retry asked to start again from the fetch
/// always fetches.
/// </para>
/// <para>
/// A fetch takes the branch's head, so a branch that moved after it was looked at gives a later
/// commit than the one asked for; the run builds what was fetched, and the step's log says so.
/// </para>
/// </remarks>
public sealed class GitFetchStep(
    SilexGisDbContext db,
    GitRemote git,
    IPipelineTokenProtector tokens,
    PipelineArtefactStore store,
    IOptions<PipelineOptions> options) : IApiStep
{
    /// <summary>The code of a fetch whose stored access token cannot be read.</summary>
    public const string TokenUnreadableCode = "pipeline.token_unreadable";

    /// <summary>The snapshot's name in <c>out/</c>.</summary>
    public const string SnapshotFile = "source.tar";

    /// <summary>The most a pipeline file may hold.</summary>
    public const long MaxDefinitionBytes = PipelineFile.MaxBytes;

    /// <summary>How many of a project's earlier fetches are looked through for a stored snapshot of the commit.</summary>
    private const int ShortCutLookBack = 20;

    public string Type => PipelineSteps.GitFetch;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var request = context.Request;
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == context.ProjectId, token);
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == request.RunId, token);
        var asked = request.Parameters.ValueKind == JsonValueKind.Object
            && request.Parameters.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String
            ? commit.GetString()
            : null;

        var work = Path.Combine(context.Folders.Root, StepContract.WorkFolder);
        Directory.CreateDirectory(work);
        var snapshot = Path.Combine(context.Folders.Output, SnapshotFile);
        string fetched;
        var shortCut = false;
        try
        {
            var source = Source(project);
            var wanted = asked ?? await git.HeadAsync(source, work, token);
            context.Progress.Report(new StepProgress(request.AttemptId, 0.1, "Fetching the commit.", DateTimeOffset.UtcNow));
            if (run.RetryFromStep != PipelineEngine.FetchStepId && await StoredSnapshotAsync(project.Id, run.Id, wanted, token) is { } stored)
            {
                await store.MaterialiseAsync(stored.Sha256, stored.SizeBytes, snapshot, token);
                fetched = wanted;
                shortCut = true;
                context.Log.Write(StepLogStreams.Engine, $"Commit {wanted[..12]} was fetched by an earlier build; its stored snapshot is used.\n");
            }
            else
            {
                await using (var file = new FileStream(snapshot, FileMode.Create, FileAccess.Write))
                {
                    fetched = await git.ArchiveAsync(source, work, file, token);
                }

                if (!string.Equals(fetched, wanted, StringComparison.Ordinal))
                {
                    context.Log.Write(
                        StepLogStreams.Engine,
                        $"The branch's head is {fetched[..12]}, not {wanted[..12]} as asked; the build is of {fetched[..12]}.\n");
                }
            }
        }
        catch (PipelineGitException e)
        {
            context.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Failed(request, e.Code);
        }
        catch (PipelineStoreException e)
        {
            context.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Failed(request, e.Code);
        }

        context.Progress.Report(new StepProgress(request.AttemptId, 0.8, "Reading the commit's files.", DateTimeOffset.UtcNow));
        var definition = Path.Combine(context.Folders.Output, PipelineDefinition.FileName);
        RepositorySnapshotFacts facts;
        try
        {
            await using var stream = File.OpenRead(snapshot);
            facts = await RepositorySnapshot.InspectAsync(stream, PipelineDefinition.FileName, definition, MaxDefinitionBytes, token);
        }
        catch (SurveyPipelineException e)
        {
            context.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Failed(request, e.Code);
        }

        var settings = options.Value;
        if (facts.Files > settings.MaxRepositoryFiles || facts.Bytes > settings.MaxRepositoryBytes)
        {
            context.Log.Write(StepLogStreams.Engine, "The commit holds more, or larger, files than this server builds.\n");
            return Failed(request, GitRemote.TooLargeCode);
        }

        switch (facts.RootFile)
        {
            case SnapshotRootFile.NotRegular:
                throw new ApiStepRefusal("pipeline.file_not_regular", "The commit's pipeline file is a link or a folder.");
            case SnapshotRootFile.TooLarge:
                throw new ApiStepRefusal("pipeline.file_too_large", "The commit's pipeline file is larger than a pipeline file may be.");
        }

        // What was built, in the log of the step that decided it: a log read while the build runs
        // says which commit it is of before anything else has a word to say.
        context.Log.Write(
            StepLogStreams.Engine,
            $"Commit {fetched[..12]}: {facts.Files} files, {facts.Bytes} bytes"
            + (facts.RootFile == SnapshotRootFile.Written ? $", with a {PipelineDefinition.FileName}.\n" : ".\n"));

        var outputs = new List<StepResultOutput> { await Output("source", snapshot, SnapshotFile, token) };
        if (facts.RootFile == SnapshotRootFile.Written)
        {
            outputs.Add(await Output("definition", definition, PipelineDefinition.FileName, token));
        }

        var data = new Dictionary<string, object?>
        {
            ["commit"] = fetched,
            ["commitTime"] = facts.CommitTime?.ToString("O", CultureInfo.InvariantCulture),
            ["files"] = facts.Files,
            ["bytes"] = facts.Bytes,
            ["linksSkipped"] = facts.Links,
            ["shortCut"] = shortCut,
            ["requested"] = asked,
        };
        return new StepResult(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            outputs,
            null,
            JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web));
    }

    private GitSource Source(PipelineProject project)
    {
        string? token = null;
        if (project.ProtectedToken is { } stored)
        {
            token = tokens.Unprotect(stored)
                ?? throw new PipelineGitException(TokenUnreadableCode, "The project's token can no longer be read on this server; enter it again.");
        }

        return new GitSource(project.RepositoryUrl, project.Branch, project.Username, token);
    }

    /// <summary>The stored snapshot of <paramref name="commit"/> from one of the project's recent fetches, when it is still in the store.</summary>
    private async Task<PipelineArtefact?> StoredSnapshotAsync(Guid projectId, Guid runId, string commit, CancellationToken ct)
    {
        var fetches = await (
            from step in db.PipelineStepRuns.AsNoTracking()
            join run in db.PipelineRuns.AsNoTracking() on step.PipelineRunId equals run.Id
            where run.PipelineProjectId == projectId && run.Id != runId && run.CommitSha == commit
                && step.StepId == PipelineEngine.FetchStepId && step.Status == PipelineStatus.Succeeded
            orderby step.FinishedAt descending
            select new { step.Id, step.ResultData })
            .Take(ShortCutLookBack)
            .ToListAsync(ct);
        foreach (var fetch in fetches.Where(f => CommitOf(f.ResultData) == commit))
        {
            var snapshot = await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineStepRunId == fetch.Id && a.Port == "source")
                .FirstOrDefaultAsync(ct);
            if (snapshot is not null && store.Exists(snapshot.Sha256))
            {
                return snapshot;
            }
        }

        return null;
    }

    private static string? CommitOf(string? resultData)
    {
        if (resultData is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(resultData);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String
            ? commit.GetString()
            : null;
    }

    private static async Task<StepResultOutput> Output(string port, string path, string name, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return new StepResultOutput(port, name, Convert.ToHexStringLower(hash), stream.Length);
    }

    private static StepResult Failed(StepRequest request, string code) =>
        new(StepContract.ResultSchema, request.AttemptId, StepContract.StatusFailed, code, null, [], null, null);
}
