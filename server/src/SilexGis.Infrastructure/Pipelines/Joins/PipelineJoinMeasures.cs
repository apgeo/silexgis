// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using CaveSurvey = Therion.Cave3D.CaveSurvey;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// What a join's three compiles measured: the project's build, the upload's own compile and the
/// trial. Lengths and depths are the model's, as a release's are; loops and pieces are the log's.
/// Only figures and station names come out of it, never a position.
/// </summary>
/// <remarks>
/// A page asks for the same three again and again, and a model takes a while to read; what one pair
/// of files said is kept in memory for some minutes under the files' digests. One model is read at a
/// time in the whole process, whoever asks: its bytes and what is made of them are many times what the
/// page shows, and a page asked for ten times over would otherwise read it ten times at once. Not in
/// the seat of <see cref="JoinWork"/>, which a survey that will not end may keep for long. The caller
/// has asked the reader's rights before.
/// </remarks>
public sealed class PipelineJoinMeasures(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    PipelineJoinBuilds builds,
    IFileStore files,
    SurveyCompilationLogReader logs,
    IMemoryCache cache,
    ILogger<PipelineJoinMeasures> logger)
{
    /// <summary>The largest model read; the viewers show none larger, and a page waits for this one.</summary>
    private const long MaxModelBytes = 128L * 1024 * 1024;

    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(20);

    private static readonly SemaphoreSlim OneModel = new(1, 1);

    /// <summary>Compares the join's ended <paramref name="trial"/> with the build <paramref name="before"/> of the same commit and the survey alone.</summary>
    public async Task<JoinComparison> CompareAsync(PipelineJoin join, PipelineRun? before, PipelineRun trial, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(join);
        ArgumentNullException.ThrowIfNull(trial);
        var summary = JoinSummary.Parse(join.Summary);
        var target = summary.Reading?.Target;
        var project = before is null ? null : await OfBuildAsync(before.Id, target, ct);
        var survey = await OfUploadAsync(join.SurveyUploadId, ct);
        var joined = await OfBuildAsync(trial.Id, target, ct);
        return JoinComparisons.Of(
            project?.Measured, survey?.Measured, joined?.Measured, Links(JoinRequest.Parse(join.Request)), Holds(joined?.Surveys, summary));
    }

    /// <summary>Whether the model of the join's ended <paramref name="trial"/> holds the new survey; null when that cannot be told.</summary>
    public async Task<bool?> SelectedAsync(PipelineJoin join, PipelineRun trial, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(join);
        ArgumentNullException.ThrowIfNull(trial);
        var summary = JoinSummary.Parse(join.Summary);
        return Holds((await OfBuildAsync(trial.Id, summary.Reading?.Target, ct))?.Surveys, summary);
    }

    /// <summary>Every station made one with another, and every one given a position, holds the survey once.</summary>
    private static int Links(JoinRequest? request) =>
        (request?.Ties ?? []).Sum(t => t.Kind == JoinTie.Equate ? Math.Max((t.Stations?.Count ?? 0) - 1, 0) : 1);

    /// <summary>
    /// Whether the joined model has a station of the new survey; null when its names cannot tell. The
    /// model's outermost names may be written or left out, so only the new survey's name and the one
    /// around it are looked for, one inside the other.
    /// </summary>
    private static bool? Holds(IReadOnlySet<string>? surveys, JoinSummary summary)
    {
        if (surveys is null || surveys.Count == 0 || summary.Reading?.NewSurvey is not { Length: > 0 } name)
        {
            return null;
        }

        var around = summary.Check?.Choices?.Place?.Survey;
        var parent = string.IsNullOrEmpty(around) ? null : around.Split('.')[0];
        return surveys.Any(s =>
        {
            var parts = s.Split('.');
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] == name && (parent is null || i == 0 || parts[i - 1] == parent))
                {
                    return true;
                }
            }

            return false;
        });
    }

    private async Task<Read?> OfBuildAsync(Guid runId, string? target, CancellationToken ct)
    {
        var model = await builds.ModelOfAsync(runId, target, ct);
        var log = (await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineRunId == runId && a.Port == "log")
                .OrderBy(a => a.Path)
                .ToListAsync(ct))
            .FirstOrDefault(a => target is null || a.TargetId is null || a.TargetId == target);
        return await ReadAsync(Of(model), Of(log), ct);

        Source? Of(PipelineArtefact? artefact) => artefact is null || !PipelineArtefactStore.IsBlobName(artefact.Sha256)
            ? null
            : new Source(Path.GetFileName(artefact.Path), artefact.Sha256, artefact.SizeBytes, () => Task.FromResult(store.OpenRead(artefact.Sha256)));
    }

    private async Task<Read?> OfUploadAsync(Guid uploadId, CancellationToken ct)
    {
        var made = await (
            from file in db.SurveyUploadFiles.AsNoTracking()
            join version in db.DocumentVersions.AsNoTracking() on file.DocumentId equals (Guid?)version.DocumentId
            join blob in db.StoredFiles.AsNoTracking() on version.Id equals blob.DocumentVersionId
            where file.SurveyUploadId == uploadId
                && (file.Role == SurveyUploadFileRole.Log || file.Role == SurveyUploadFileRole.Output)
                && file.Status == SurveyUploadFileStatus.Stored
                && version.IsCurrent
                && blob.ConvertedFromFileId == null
            orderby file.CreatedAt, file.Id
            select new { file.Role, file.Name, blob.Sha256, blob.SizeBytes, blob.StoragePath })
            .ToListAsync(ct);
        var all = made.Select(m => (m.Role, Source: new Source(m.Name, m.Sha256, m.SizeBytes, () => files.OpenReadAsync(m.StoragePath, ct)))).ToList();
        var model = all.Where(m => m.Role == SurveyUploadFileRole.Output)
            .Select(m => m.Source)
            .Where(s => IsModel(s.Name))
            .OrderBy(s => s.Name.EndsWith(".lox", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();
        return await ReadAsync(model, all.Where(m => m.Role == SurveyUploadFileRole.Log).Select(m => m.Source).FirstOrDefault(), ct);
    }

    private static bool IsModel(string name) =>
        name.EndsWith(".lox", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".3d", StringComparison.OrdinalIgnoreCase);

    private async Task<Read?> ReadAsync(Source? model, Source? log, CancellationToken ct)
    {
        if (model is null && log is null)
        {
            return null;
        }

        var key = (typeof(PipelineJoinMeasures), model?.Sha256, log?.Sha256);
        if (cache.TryGetValue(key, out Read? known) && known is not null)
        {
            return known;
        }

        await OneModel.WaitAsync(ct);
        try
        {
            // Whoever had the seat before may have read the same files.
            if (!cache.TryGetValue(key, out known) || known is null)
            {
                known = await ReadNowAsync(model, log, ct);
                cache.Set(key, known, Kept);
            }

            return known;
        }
        finally
        {
            OneModel.Release();
        }
    }

    private async Task<Read> ReadNowAsync(Source? model, Source? log, CancellationToken ct)
    {
        var (length, depth, surveys) = await OfModelAsync(model, ct);
        var figures = await TextAsync(log, ct) is { } text ? logs.ReadFigures(SandboxedLogName, text) : null;
        return new Read(
            new JoinMeasured(
                new JoinFigures(length, depth, figures?.LoopCount, figures?.AverageLoopErrorPercent, figures?.ConnectedComponents),
                [.. (figures?.Loops ?? []).Select(l => new JoinLoop(l.RelativeErrorPercent, l.AbsoluteErrorM, l.LengthM, l.Stations))],
                figures?.HasNoControlPoints,
                figures?.TotalLengthM),
            surveys);
    }

    private async Task<(double? LengthM, double? DepthM, IReadOnlySet<string> Surveys)> OfModelAsync(Source? source, CancellationToken ct)
    {
        var none = ((double?)null, (double?)null, (IReadOnlySet<string>)new HashSet<string>());
        if (source is null || source.SizeBytes > MaxModelBytes)
        {
            return none;
        }

        try
        {
            await using var stream = await source.Open();
            using var bytes = new MemoryStream((int)source.SizeBytes);
            await stream.CopyToAsync(bytes, ct);
            var model = CaveModelReader.Read(bytes.ToArray(), source.Name);
            var passages = model.IsExtendedElevation ? null : ReleaseFigures.OfPassages(model);
            return (passages?.LengthM, passages?.DepthM, SurveysOf(model));
        }
        catch (Exception e) when (e is CaveFileFormatException or IOException)
        {
            logger.LogWarning("The model {Sha256} could not be read for a join's figures: {ExceptionType}", source.Sha256, e.GetType().Name);
            return none;
        }
    }

    /// <summary>The surveys that hold a station of the model, outermost name first, as in <c>system.north</c>.</summary>
    private static HashSet<string> SurveysOf(CaveModel model)
    {
        var surveys = new HashSet<string>(StringComparer.Ordinal);
        var byId = new Dictionary<uint, CaveSurvey>();
        foreach (var survey in model.Surveys)
        {
            byId.TryAdd(survey.Id, survey);
        }

        var paths = new Dictionary<uint, string>();
        foreach (var station in model.Stations)
        {
            if (station.SurveyId is { } id)
            {
                if (!paths.TryGetValue(id, out var path))
                {
                    paths[id] = path = PathOf(id, byId);
                }

                surveys.Add(path);
            }
            else if (station.Name.LastIndexOf(model.SeparatorChar) is > 0 and var at)
            {
                surveys.Add(station.Name[..at].Replace(model.SeparatorChar, '.'));
            }
        }

        surveys.Remove(string.Empty);
        return surveys;
    }

    private static string PathOf(uint id, Dictionary<uint, CaveSurvey> byId)
    {
        // The file says who the parent is, so a circle in it must not be followed for ever.
        var names = new List<string>();
        for (var step = 0; step < 64 && byId.TryGetValue(id, out var survey); step++)
        {
            if (survey.Name.Length > 0)
            {
                names.Add(survey.Name);
            }

            if (survey.ParentId == id)
            {
                break;
            }

            id = survey.ParentId;
        }

        names.Reverse();
        return string.Join('.', names);
    }

    private async Task<string?> TextAsync(Source? source, CancellationToken ct)
    {
        if (source is null || source.SizeBytes > ReleaseRecordStep.MaxLogBytes)
        {
            return null;
        }

        try
        {
            await using var stream = await source.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(ct);
        }
        catch (IOException e)
        {
            logger.LogWarning("The log {Sha256} could not be read for a join's figures: {ExceptionType}", source.Sha256, e.GetType().Name);
            return null;
        }
    }

    private const string SandboxedLogName = SandboxedTherionRunner.LogFileName;

    private sealed record Source(string Name, string Sha256, long SizeBytes, Func<Task<Stream>> Open);

    private sealed record Read(JoinMeasured Measured, IReadOnlySet<string> Surveys);
}
