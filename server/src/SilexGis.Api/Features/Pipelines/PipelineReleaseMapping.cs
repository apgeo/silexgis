// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A link's releases as the API answers them: a release's summary and manifest, the targets with
/// what is Live for each, and what a link's own answer shows of them.
/// </summary>
/// <remarks>
/// Nothing here carries a coordinate, a corner or a store path: a manifest row gives its file's
/// name, size and hash, and what publishing it asks.
/// </remarks>
internal static class PipelineReleaseMapping
{
    /// <summary>
    /// The link's answer with what it shows of its releases: Live, the newest release, a publication
    /// under way, its targets — each only as far as the caller may open the release or publication
    /// it names (<paramref name="floor"/>).
    /// </summary>
    public static async Task<PipelineProjectDto> WithReleasesAsync(
        SilexGisDbContext db, PipelineProjectDto dto, Feature cave, PipelineRowFloor floor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(floor);
        var everyLive = await PipelineReleases.LiveAsync(db, dto.Id, ct);
        var live = await floor.OpenLiveAsync(everyLive, ct);
        var targets = await TargetsAsync(db, dto.Id, cave, live, ct);
        var archive = await ArchiveLiveAsync(db, dto.Id, everyLive, floor, ct);
        var newestLive = archive ?? live.OrderByDescending(t => t.PublicationNumber).FirstOrDefault();
        var applyingRow = await (
                from p in db.PipelinePublications.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on p.PipelineReleaseId equals r.Id
                where p.PipelineProjectId == dto.Id && p.Status == PipelinePublicationStatus.Applying
                orderby p.Number descending
                select new { Dto = new PipelineApplyingDto(p.Number, r.Number, p.StartedAt == null), p.CoveredCaves })
            .FirstOrDefaultAsync(ct);
        var applying = applyingRow is not null && await floor.OpensAsync(applyingRow.CoveredCaves, ct) ? applyingRow.Dto : null;

        // The newest release the caller may open. Whether it waits is asked of what is Live for
        // every target, opened or not: a target held Live by a newer release the caller does not
        // see is not waiting for this one.
        var releases = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == dto.Id)
            .OrderByDescending(r => r.Number)
            .Select(r => new { r.Id, r.Number, r.CommitSha, r.CreatedAt, r.CoveredCaves })
            .ToListAsync(ct);
        var newest = (await floor.OpenAsync(releases, r => r.CoveredCaves, ct)).FirstOrDefault();
        PipelineNewestReleaseDto? newestRelease = null;
        if (newest is not null)
        {
            var itsTargets = await db.PipelineReleaseOutputs.AsNoTracking()
                .Where(o => o.PipelineReleaseId == newest.Id).Select(o => o.TargetId).Distinct().ToListAsync(ct);
            var behind = await PipelineReleases.BehindAsync(
                db,
                dto.Id,
                newest.Number,
                itsTargets,
                everyLive.ToDictionary(t => t.TargetId, t => t.ReleaseNumber, StringComparer.Ordinal),
                sourcesPublishedNow: null,
                ct);
            newestRelease = new PipelineNewestReleaseDto(newest.Number, newest.CommitSha, newest.CreatedAt, behind && applyingRow is null);
        }

        return await PipelineDataMapping.WithDataAsync(db, dto with
        {
            CaveName = cave.Name,
            Live = newestLive is null
                ? null
                : new PipelineLiveDto(
                    newestLive.ReleaseNumber,
                    newestLive.PublicationNumber,
                    newestLive.PublishedAt,
                    archive is not null || live.All(t => t.ReleaseId == newestLive.ReleaseId)),
            NewestRelease = newestRelease,
            Applying = applying,
            Targets = targets,
            SlotsNeedProtecting = await PipelineSlots.NeedProtectingAsync(db, dto.Id, ct),
        }, ct);
    }

    /// <summary>
    /// The newest publication of a release of sources alone, when no later publication has made a
    /// target Live; null otherwise. Such a release — all an installation without a compiler records —
    /// has no target to be Live for: its publication files the archive as a version of the link's
    /// cave. Without this the link would say nothing is published, and its release would wait to be
    /// published, once it has been. Null as well when the caller may not open it (<c>floor</c>).
    /// </summary>
    private static async Task<TargetLive?> ArchiveLiveAsync(
        SilexGisDbContext db, Guid projectId, IReadOnlyList<TargetLive> live, PipelineRowFloor floor, CancellationToken ct)
    {
        var archive = await (
                from p in db.PipelinePublications.AsNoTracking()
                where p.PipelineProjectId == projectId && p.Stage == PipelineStageNames.Live && p.Status == PipelinePublicationStatus.Applied
                join r in db.PipelineReleases.AsNoTracking() on p.PipelineReleaseId equals r.Id
                where r.ArchiveOnly
                orderby p.Number descending
                select new { Live = new TargetLive(string.Empty, r.Id, r.Number, p.Id, p.Number, p.FinishedAt), p.CoveredCaves })
            .FirstOrDefaultAsync(ct);
        // Shown instead of the targets only when it is newer than every one of them, by publication
        // and by release: an older release of sources published again by hand files nothing new
        // and does not stand for what the targets' things hold.
        if (archive is null
            || !live.All(t => t.PublicationNumber < archive.Live.PublicationNumber && t.ReleaseNumber < archive.Live.ReleaseNumber))
        {
            return null;
        }

        return await floor.OpensAsync(archive.CoveredCaves, ct) ? archive.Live : null;
    }

    /// <summary>
    /// The link's targets: those its definition names now, in its order, then any other target a
    /// release, a publication or a binding still names — each with the cave it publishes to and what
    /// is Live for it.
    /// </summary>
    public static async Task<IReadOnlyList<PipelineTargetDto>> TargetsAsync(
        SilexGisDbContext db, Guid projectId, Feature cave, IReadOnlyList<TargetLive> live, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cave);
        var inDefinition = await PipelineCaves.DefinitionTargetsAsync(db, projectId, ct);
        var released = await (
                from o in db.PipelineReleaseOutputs.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on o.PipelineReleaseId equals r.Id
                where r.PipelineProjectId == projectId
                select o.TargetId)
            .Distinct()
            .ToListAsync(ct);
        var bindings = await db.PipelineProjectTargets.AsNoTracking()
            .Where(b => b.PipelineProjectId == projectId)
            .ToDictionaryAsync(b => b.TargetId, StringComparer.Ordinal, ct);

        // The bound caves' names, read through the ordinary filters: a cave in the bin is fed by
        // nobody, and is shown as gone until it is restored.
        var boundIds = bindings.Values.Select(b => b.CaveFeatureId).OfType<Guid>().Distinct().ToList();
        var boundCaves = await db.Features.AsNoTracking()
            .Where(f => boundIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);

        var ids = new List<string>(inDefinition);
        foreach (var other in released.Concat(live.Select(l => l.TargetId)).Concat(bindings.Keys).Order(StringComparer.Ordinal))
        {
            if (!ids.Contains(other, StringComparer.Ordinal))
            {
                ids.Add(other);
            }
        }

        return [.. ids.Select(id =>
        {
            var named = inDefinition.Contains(id, StringComparer.Ordinal);
            var shown = live.FirstOrDefault(l => l.TargetId == id);
            var binding = bindings.GetValueOrDefault(id);
            if (binding is null || binding.CaveFeatureId == cave.Id)
            {
                return new PipelineTargetDto(id, named, cave.Id, cave.Name, false, false, shown?.ReleaseNumber, shown?.PublicationNumber);
            }

            var present = binding.CaveFeatureId is { } bound && boundCaves.ContainsKey(bound);
            var feeds = present && named;
            return new PipelineTargetDto(
                id,
                named,
                feeds ? binding.CaveFeatureId : null,
                feeds ? boundCaves[binding.CaveFeatureId!.Value] : null,
                true,
                !present,
                shown?.ReleaseNumber,
                shown?.PublicationNumber);
        })];
    }

    /// <summary>Releases as the list shows them, with whether each has its files and the targets it is Live for.</summary>
    /// <remarks>
    /// The targets a release is Live for, and whether it is the newest, are told as far as the caller
    /// may open the publication that made it Live and the newer releases (<paramref name="floor"/>).
    /// </remarks>
    public static async Task<IReadOnlyList<PipelineReleaseSummaryDto>> SummariesAsync(
        SilexGisDbContext db, Guid projectId, IReadOnlyList<PipelineRelease> releases, PipelineRowFloor floor,
        PipelineProjectRights rights, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(floor);
        var ids = releases.Select(r => r.Id).ToList();
        var available = await PipelineReleasesSql.FilesAvailableAsync(db, ids, ct);
        var live = await floor.LiveAsync(projectId, ct);
        var lists = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId)
            .OrderByDescending(r => r.Number)
            .Select(r => new { r.Number, r.CoveredCaves })
            .ToListAsync(ct);
        var newest = (await floor.OpenAsync(lists, r => r.CoveredCaves, ct)).Select(r => (int?)r.Number).FirstOrDefault();
        var runIds = releases.Select(r => r.RunId).OfType<Guid>().ToList();
        var runs = (await db.PipelineRuns.AsNoTracking().Where(r => runIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct)).ToHashSet();
        var points = await ReleaseStages.NewestMovesAsync(db, projectId, ct);
        var been = (await db.PipelineStageMoves.AsNoTracking()
                .Where(m => ids.Contains(m.PipelineReleaseId))
                .Select(m => new { m.PipelineReleaseId, m.Name })
                .Distinct()
                .ToListAsync(ct))
            .ToLookup(m => m.PipelineReleaseId, m => m.Name);
        return [.. releases.Select(r => new PipelineReleaseSummaryDto(
            r.Number,
            r.SourceRef,
            r.CommitSha,
            r.CommitTime,
            r.CreatedAt,
            OriginName(r.Origin),
            r.ArchiveOnly,
            available.Contains(r.Id),
            [.. live.Where(l => l.ReleaseId == r.Id).Select(l => l.TargetId)],
            r.Number == newest,
            FiguresOf(r.Figures),
            MissingOf(r.Missing),
            r.RunId is { } run && runs.Contains(run) ? run : null,
            PipelineCheckResultDto.Of(CheckReport.Read(r.Checks)),
            PipelineStageEndpoints.Of(r, been[r.Id].ToHashSet(StringComparer.Ordinal), points, rights)))];
    }

    /// <summary>A release's page: its summary, its manifest one row per output, and the publications that published it the caller may open.</summary>
    public static async Task<PipelineReleaseDto> ToDtoAsync(
        SilexGisDbContext db, PipelineRelease release, PipelineRowFloor floor, PipelineProjectRights rights, CancellationToken ct)
    {
        var summary = (await SummariesAsync(db, release.PipelineProjectId, [release], floor, rights, ct))[0];
        var files = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id)
            .OrderBy(o => o.TargetId).ThenBy(o => o.OutputId).ThenBy(o => o.Part)
            .ToListAsync(ct);
        var applied = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineReleaseId == release.Id && p.Status == PipelinePublicationStatus.Applied)
            .OrderBy(p => p.Number)
            .Select(p => new { p.Number, p.CoveredCaves })
            .ToListAsync(ct);
        var publications = (await floor.OpenAsync(applied, p => p.CoveredCaves, ct)).Select(p => p.Number).ToList();
        return new PipelineReleaseDto(
            summary,
            release.Template,
            release.DefinitionSource == PipelineDefinitionSource.Repository ? "repository" : "project",
            [.. files.GroupBy(f => (f.TargetId, f.OutputId)).Select(g => OutputOf([.. g]))],
            publications);
    }

    /// <summary>Two releases side by side: each output by hash, each target's figures and their differences.</summary>
    public static async Task<PipelineReleaseComparisonDto> CompareAsync(
        SilexGisDbContext db, PipelineRelease here, PipelineRelease there, CancellationToken ct)
    {
        var ids = new[] { here.Id, there.Id };
        var files = await db.PipelineReleaseOutputs.AsNoTracking().Where(o => ids.Contains(o.PipelineReleaseId)).ToListAsync(ct);
        var outputs = files
            .GroupBy(f => (f.TargetId, f.OutputId))
            .OrderBy(g => g.Key.TargetId, StringComparer.Ordinal).ThenBy(g => g.Key.OutputId, StringComparer.Ordinal)
            .Select(g =>
            {
                var mine = g.Where(f => f.PipelineReleaseId == here.Id).OrderBy(f => f.Part).ToList();
                var theirs = g.Where(f => f.PipelineReleaseId == there.Id).OrderBy(f => f.Part).ToList();
                var state = (mine.Count, theirs.Count) switch
                {
                    (> 0, 0) => "onlyHere",
                    (0, > 0) => "onlyThere",
                    _ => mine.Select(f => f.Sha256).SequenceEqual(theirs.Select(f => f.Sha256), StringComparer.Ordinal) ? "equal" : "different",
                };
                return new ReleaseOutputComparisonDto(
                    g.Key.TargetId,
                    g.Key.OutputId,
                    state,
                    mine.Count > 0 ? mine.Sum(f => f.SizeBytes) : null,
                    theirs.Count > 0 ? theirs.Sum(f => f.SizeBytes) : null);
            })
            .ToList();

        var mineFigures = FiguresOf(here.Figures).ToDictionary(f => f.TargetId, StringComparer.Ordinal);
        var theirFigures = FiguresOf(there.Figures).ToDictionary(f => f.TargetId, StringComparer.Ordinal);
        var targets = mineFigures.Keys.Union(theirFigures.Keys, StringComparer.Ordinal)
            .Union(files.Select(f => f.TargetId), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(t =>
            {
                var a = mineFigures.GetValueOrDefault(t);
                var b = theirFigures.GetValueOrDefault(t);
                return new ReleaseFiguresComparisonDto(
                    t, a, b, a?.LengthM - b?.LengthM, a?.DepthM - b?.DepthM);
            })
            .ToList();
        return new PipelineReleaseComparisonDto(here.Number, there.Number, outputs, targets);
    }

    /// <summary>What a release's figures say of each target, in the targets' order.</summary>
    public static IReadOnlyList<ReleaseTargetFiguresDto> FiguresOf(string figures)
    {
        if (JsonNode.Parse(figures) is not JsonObject byTarget)
        {
            return [];
        }

        return [.. byTarget
            .OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new ReleaseTargetFiguresDto(
                t.Key,
                Decimal(t.Value, ReleaseFigures.LengthM),
                Decimal(t.Value, ReleaseFigures.DepthM),
                t.Value is JsonObject o && o[ReleaseFigures.Georeferenced] is JsonValue g && g.TryGetValue<bool>(out var flag) ? flag : null))];
    }

    private static decimal? Decimal(JsonNode? target, string member) =>
        target is JsonObject o && o[member] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;

    private static IReadOnlyList<ReleaseMissingDto> MissingOf(string missing)
    {
        using var document = JsonDocument.Parse(missing);
        return document.RootElement.ValueKind != JsonValueKind.Array
            ? []
            : [.. document.RootElement.EnumerateArray()
                .Where(m => m.ValueKind == JsonValueKind.Object)
                .Select(m => new ReleaseMissingDto(
                    m.TryGetProperty("target", out var t) ? t.GetString() ?? string.Empty : string.Empty,
                    m.TryGetProperty("output", out var o) ? o.GetString() ?? string.Empty : string.Empty))];
    }

    /// <summary>One output of a manifest: its first file's name and hash, the size of all its files, and what its <c>publish</c> asks.</summary>
    private static ReleaseOutputDto OutputOf(IReadOnlyList<PipelineReleaseOutput> files)
    {
        var first = files[0];
        using var publish = JsonDocument.Parse(first.Publish);
        var root = publish.RootElement;
        return new ReleaseOutputDto(
            first.TargetId,
            first.OutputId,
            first.Export,
            PipelineRunEndpoints.FileNameOf(first.Path),
            files.Sum(f => f.SizeBytes),
            first.Sha256,
            files.Count,
            root.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.String ? to.GetString()! : "none",
            root.TryGetProperty("current", out var current) && current.ValueKind == JsonValueKind.True,
            root.TryGetProperty("placement", out var placement) && placement.ValueKind == JsonValueKind.String ? placement.GetString() : null);
    }

    private static string OriginName(PipelineReleaseOrigin origin) => origin switch
    {
        PipelineReleaseOrigin.Approved => "approved",
        _ => "outside",
    };
}
