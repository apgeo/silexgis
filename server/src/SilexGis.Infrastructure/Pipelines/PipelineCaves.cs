// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The caves a linked repository covers: the one list every question about a link, its builds and
/// its files asks the floor of, and the one answer to which cave a target writes.
/// </summary>
/// <remarks>
/// <para>
/// A link covers its own cave and every cave one of its targets is bound to — and a link to a
/// repository on the installation's own git server every cave that repository is held to as well.
/// A Therion project
/// holds the fixed points of each, and a build's log and files can quote any of them, so whoever
/// opens the link, a build or a file must be able to place every one exactly — a person who places
/// one and not another is told there is nothing there.
/// </para>
/// <para>
/// A binding is a person's statement that the repository holds that cave, and it counts until a
/// person takes it back through the unbinding route, which asks the right things. A target the
/// definition no longer names — taken out of the stored settings, or renamed or removed by a commit
/// to the repository's own pipeline file — publishes nothing, but its binding still holds the link
/// to its cave: the repository still holds the cave's survey whatever the file lists. A bound cave
/// in the bin is placed by nobody, so it is left out of the link's own list — deleting one cave does
/// not close the link to everybody — and its target is published nowhere until it is restored; a
/// bound cave purged for good is left out the same way.
/// </para>
/// <para>
/// A build, a release and a publication are held as well to the caves on their own row, for good:
/// unbinding a target later does not open them to people who cannot place the cave it was bound to
/// then. A build's row is strict when it is planned: it names every bound cave, in the bin or not,
/// since the build compiles and snapshots the repository whatever the bin holds, and it names
/// <see cref="GoneCave"/> for a binding whose cave was purged. On a row a cave in the bin still
/// counts — nobody places it, so the thing stays closed until the cave comes back — and an id that
/// names no cave any more, a cave purged for good, is placed by full administrators alone: the
/// position of a cave somebody removed is still its position.
/// </para>
/// </remarks>
public static class PipelineCaves
{
    /// <summary>
    /// What a build's own list names for a target bound to a cave that was purged for good: the
    /// binding lost the cave's id with the cave, and the build still compiled that cave's survey.
    /// It names no cave, so, like the id of any purged cave, it is placed by full administrators alone.
    /// </summary>
    public static readonly Guid GoneCave = Guid.Empty;

    /// <summary>The link's own cave first, then each cave a binding of the link names that is a cave out of the bin, each once.</summary>
    public static async Task<IReadOnlyList<Guid>> CoveredAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        return await CountedAsync(db, project, await BoundCavesAsync(db, project, ct), ct);
    }

    /// <summary>
    /// <see cref="CoveredAsync(SilexGisDbContext, PipelineProject, CancellationToken)"/> as it would
    /// be with <paramref name="targetId"/> bound to <paramref name="caveId"/> — the link's own cave
    /// unbinds it — for a binding being decided before it is saved.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> CoveredWithAsync(
        SilexGisDbContext db, PipelineProject project, string targetId, Guid caveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var bindings = (await BoundCavesAsync(db, project, ct)).Where(b => b.TargetId != targetId).ToList();
        if (caveId != project.CaveFeatureId)
        {
            bindings.Add(new Binding(targetId, caveId));
        }

        return await CountedAsync(db, project, bindings, ct);
    }

    /// <summary>
    /// The caves a build being planned now is held to for good: the link's own cave, every cave a
    /// binding names whether or not it is in the bin, and <see cref="GoneCave"/> when a binding's
    /// cave was purged. The planner does not know caves: whatever the bin holds, the build compiles
    /// the repository and keeps its snapshot, which hold every one of them.
    /// </summary>
    public static Task<IReadOnlyList<Guid>> HeldByBuildAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct) =>
        UnfilteredAsync(db, project, ct);

    /// <summary>
    /// Every cave the link is bound to as the bindings are written, filtering nothing: its own cave
    /// first, every bound cave whether or not it is in the bin, and <see cref="GoneCave"/> for a
    /// binding whose cave was purged — each once.
    /// </summary>
    /// <remarks>
    /// For a rule that has to judge every one of them and fail closed: what may be told to an
    /// outside address or served to the public. <see cref="CoveredAsync(SilexGisDbContext, PipelineProject, CancellationToken)"/>
    /// leaves a binned or purged cave out, which is right for the floor — deleting one cave must not
    /// close a repository to its own members for good — and wrong for those: a cave that is gone is
    /// not a cave that may be named, and its id names no cave, so whoever asks it of the register
    /// finds nothing to call publishable.
    /// </remarks>
    public static async Task<IReadOnlyList<Guid>> UnfilteredAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var bindings = await BoundCavesAsync(db, project, ct);
        return [.. new[] { project.CaveFeatureId }.Concat(bindings.Select(b => b.CaveId ?? GoneCave)).Distinct()];
    }

    /// <summary>
    /// <see cref="CoveredAsync(SilexGisDbContext, PipelineProject, CancellationToken)"/>, then the
    /// caves the build was planned for that the link no longer covers.
    /// </summary>
    public static Task<IReadOnlyList<Guid>> CoveredAsync(
        SilexGisDbContext db, PipelineProject project, PipelineRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        return CoveredAsync(db, project, run.CoveredCaves, ct);
    }

    /// <summary>
    /// The link's caves together with the caves on a build's, a release's or a publication's own
    /// row, given as it is stored — for a caller that read the list without loading the row. An id
    /// on the row that names no cave any more stays on the list: whoever asks it of a reader finds
    /// no cave, and only a full administrator is let past one (see the remarks above).
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> CoveredAsync(
        SilexGisDbContext db, PipelineProject project, IReadOnlyCollection<Guid>? held, CancellationToken ct)
    {
        var now = await CoveredAsync(db, project, ct);
        return [.. now, .. Beyond(now, held)];
    }

    /// <summary>
    /// The caves on a row's own list that are not on <paramref name="now"/> — the link's list,
    /// computed once by a caller that asks it of many rows — each once.
    /// </summary>
    public static IReadOnlyList<Guid> Beyond(IReadOnlyCollection<Guid> now, IReadOnlyCollection<Guid>? held)
    {
        ArgumentNullException.ThrowIfNull(now);
        return held is not { Count: > 0 } ? [] : [.. held.Where(id => !now.Contains(id)).Distinct()];
    }

    /// <summary>Of <paramref name="caveIds"/>, those that name no cave any more, in the bin or out: purged for good.</summary>
    public static async Task<IReadOnlyList<Guid>> GoneAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caveIds);
        if (caveIds.Count == 0)
        {
            return [];
        }

        var ids = caveIds.Distinct().ToArray();
        var existing = await db.Features.IgnoreQueryFilters().AsNoTracking()
            .Where(f => ids.Contains(f.Id))
            .Select(f => f.Id)
            .ToListAsync(ct);
        return [.. ids.Where(id => !existing.Contains(id))];
    }

    /// <summary>
    /// The caves a publication of <paramref name="targets"/> out of <paramref name="release"/> is
    /// held to: the link's caves, the release's own, and the cave each target published writes.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> OfPublicationAsync(
        SilexGisDbContext db, PipelineProject project, PipelineRelease release, IReadOnlyCollection<string> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(targets);
        var covered = (await CoveredAsync(db, project, release.CoveredCaves, ct)).ToList();
        foreach (var target in targets)
        {
            if (await CaveOfTargetAsync(db, project, target, ct) is { } caveId && !covered.Contains(caveId))
            {
                covered.Add(caveId);
            }
        }

        return covered;
    }

    /// <summary>
    /// Of the vector layers, map sheets and documents <paramref name="ids"/>, those a linked repository writes or once wrote,
    /// each with every cave that repository is linked to now, filtering nothing: its own cave, every
    /// bound cave in the bin or not, <see cref="GoneCave"/> for a binding whose cave was purged, and
    /// every cave its repository on the installation's own git server is held to.
    /// </summary>
    /// <remarks>
    /// Asked at each read of such a thing, so that a cave linked after it was made counts at once and
    /// one unlinked stops counting; what it was made over is kept on the thing itself.
    /// </remarks>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> OfThingsAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var caves = new Dictionary<Guid, HashSet<Guid>>();
        if (ids.Count == 0)
        {
            return caves;
        }

        // A slot names one thing, in the column of its kind; each column is asked by itself, so that its index serves.
        var asked = ids.Distinct().ToArray();
        var links = await (
                from slot in db.PipelineSlots.AsNoTracking()
                where (slot.GeofileId != null && asked.Contains(slot.GeofileId.Value))
                    || (slot.GeoreferencedMapId != null && asked.Contains(slot.GeoreferencedMapId.Value))
                    || (slot.DocumentId != null && asked.Contains(slot.DocumentId.Value))
                join project in db.PipelineProjects.AsNoTracking().IgnoreQueryFilters() on slot.PipelineProjectId equals project.Id
                select new { ThingId = (slot.GeofileId ?? slot.GeoreferencedMapId ?? slot.DocumentId)!.Value, project.Id, project.CaveFeatureId, project.HostedRepository })
            .Distinct()
            .ToListAsync(ct);
        if (links.Count == 0)
        {
            return caves;
        }

        var projects = links.Select(l => l.Id).Distinct().ToArray();
        var bound = (await db.PipelineProjectTargets.AsNoTracking()
                .Where(t => projects.Contains(t.PipelineProjectId))
                .Select(t => new { t.PipelineProjectId, t.CaveFeatureId })
                .ToListAsync(ct))
            .ToLookup(t => t.PipelineProjectId, t => t.CaveFeatureId ?? GoneCave);
        var names = links.Select(l => l.HostedRepository).OfType<string>().Distinct().ToArray();
        var held = names.Length == 0
            ? null
            : (await db.GitHostedRepositoryCaves.AsNoTracking()
                .Where(c => names.Contains(c.RepositoryName))
                .Select(c => new { c.RepositoryName, c.CaveFeatureId })
                .ToListAsync(ct))
            .ToLookup(c => c.RepositoryName, c => c.CaveFeatureId);
        foreach (var link in links)
        {
            if (!caves.TryGetValue(link.ThingId, out var of))
            {
                caves[link.ThingId] = of = [];
            }

            of.Add(link.CaveFeatureId);
            of.UnionWith(bound[link.Id]);
            if (link.HostedRepository is { } name && held is not null)
            {
                of.UnionWith(held[name]);
            }
        }

        return caves;
    }

    /// <summary>
    /// Whether what <paramref name="release"/> and <paramref name="publication"/> were made over is
    /// the link's own cave alone — a link of one cave, as far as these two rows know.
    /// </summary>
    public static bool OneCave(PipelineProject project, PipelineRelease release, PipelinePublication publication)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(publication);
        return release.CoveredCaves.Concat(publication.CoveredCaves).All(id => id == project.CaveFeatureId);
    }

    /// <summary>
    /// The cave <paramref name="targetId"/> writes now: the link's own when the target is not bound,
    /// the bound cave when it is — null when that cave is in the bin or gone for good, and null when
    /// the link's definition no longer names the target: such a binding is kept, and holds the link
    /// to its cave, but publishes nothing until the target comes back.
    /// </summary>
    public static async Task<Guid?> CaveOfTargetAsync(
        SilexGisDbContext db, PipelineProject project, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var binding = await db.PipelineProjectTargets.AsNoTracking()
            .Where(t => t.PipelineProjectId == project.Id && t.TargetId == targetId)
            .Select(t => new { t.CaveFeatureId })
            .FirstOrDefaultAsync(ct);
        if (binding is null)
        {
            return project.CaveFeatureId;
        }

        if (binding.CaveFeatureId is not { } caveId
            || !(await DefinitionTargetsAsync(db, project.Id, ct)).Contains(targetId, StringComparer.Ordinal))
        {
            return null;
        }

        // Read through the ordinary filters: a cave in the bin is written by nobody.
        return await db.Features.AsNoTracking().AnyAsync(f => f.Id == caveId, ct) ? caveId : null;
    }

    /// <summary>
    /// The targets the link's definition names now: those of the pipeline file its newest build
    /// read from the repository; else the targets its stored settings give of their own; else, for
    /// settings that only name a template, those the newest build with a plan built.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DefinitionTargetsAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        var newest = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId && r.Plan != null)
            .Where(PipelineRun.IsOrdinary)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Plan, r.DefinitionSource })
            .FirstOrDefaultAsync(ct);
        IReadOnlyList<string>? planned = newest?.Plan is { } plan && RunPlan.Parse(plan) is { } read
            ? [.. read.Steps.Select(s => s.Target).OfType<string>().Distinct(StringComparer.Ordinal)]
            : null;
        if (planned is not null && newest!.DefinitionSource == PipelineDefinitionSource.Repository)
        {
            return planned;
        }

        var stored = await db.PipelineProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Definition).SingleAsync(ct);
        if (JsonNode.Parse(stored) is JsonObject { } document && document["targets"] is JsonArray targets)
        {
            return [.. targets.OfType<JsonObject>().Select(t => t["id"]?.GetValue<string>()).OfType<string>()];
        }

        return planned ?? [];
    }

    private sealed record Binding(string TargetId, Guid? CaveId);

    /// <summary>Every binding of the link to a cave other than its own, its cave null once purged.</summary>
    private static async Task<List<Binding>> BoundCavesAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct) =>
        await db.PipelineProjectTargets.AsNoTracking()
            .Where(t => t.PipelineProjectId == project.Id && t.CaveFeatureId != project.CaveFeatureId)
            .OrderBy(t => t.TargetId)
            .Select(t => new Binding(t.TargetId, t.CaveFeatureId))
            .ToListAsync(ct);

    /// <summary>
    /// The link's own cave, then the caves of <paramref name="bindings"/> that are caves now — read
    /// through the bin's filter — then, for a link to a repository on the installation's own git
    /// server, every other cave that repository is held to.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> CountedAsync(
        SilexGisDbContext db, PipelineProject project, IEnumerable<Binding> bindings, CancellationToken ct)
    {
        var bound = bindings.Select(b => b.CaveId).OfType<Guid>().Where(id => id != project.CaveFeatureId).Distinct().ToArray();
        IReadOnlyList<Guid> covered = [project.CaveFeatureId];
        if (bound.Length > 0)
        {
            var present = await db.Features.AsNoTracking().Where(f => bound.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct);
            covered = [project.CaveFeatureId, .. bound.Where(present.Contains)];
        }

        return await WithRepositoryAsync(db, project, covered, ct);
    }

    /// <summary>
    /// <paramref name="covered"/>, then — for a link to a repository on the installation's own git
    /// server — every cave of that repository's set not on it already.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A hosted repository's history keeps every survey any of its links ever pushed, so every link
    /// that builds it — and every build, log and file it makes — holds all of them: the clone and
    /// SilexGIS's own copy of the same tree are refused to the same people. The set only grows; the
    /// link that brought a cave in may be gone, and its cave still counts here.
    /// </para>
    /// <para>
    /// Every cave of the set counts as it stands, the bin included: one in the bin is placed by
    /// nobody, so the link and what it made stay closed until the cave is restored; one purged for
    /// good is placed by full administrators alone, until one of them takes it out of the set. A
    /// link to a typed address keeps the list of its own caves.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<Guid>> WithRepositoryAsync(
        SilexGisDbContext db, PipelineProject project, IReadOnlyList<Guid> covered, CancellationToken ct)
    {
        if (project.HostedRepository is not { } name)
        {
            return covered;
        }

        var held = await db.GitHostedRepositoryCaves.AsNoTracking()
            .Where(c => c.RepositoryName == name)
            .OrderBy(c => c.AddedAt).ThenBy(c => c.CaveFeatureId)
            .Select(c => c.CaveFeatureId)
            .ToListAsync(ct);
        return [.. covered, .. Beyond(covered, held)];
    }
}
