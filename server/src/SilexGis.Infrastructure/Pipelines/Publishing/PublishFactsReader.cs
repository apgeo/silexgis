// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Gathers what a publication's plan is decided from, as things are at the moment of asking: each
/// target's cave and what its record holds, who holds the cave's current mark, what the publisher
/// may create, and each slot's thing as its own writer reads it.
/// </summary>
/// <remarks>
/// The slots' facts come from the writers, each registered for its role, because only the code that
/// owns a kind of thing knows where the hash of the file it holds now is. A role with no writer on
/// this server makes nothing: its slots read as empty and creating in it is not offered, so such an
/// output is withheld rather than failing the publication.
/// </remarks>
public sealed class PublishFactsReader(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    PipelineArtefactStore buildStore,
    ShapefileArchive shapefiles,
    IEnumerable<ISlotWriter> writers)
{
    /// <summary>
    /// Whether this server places a sheet by its survey's box: it does not, so a sheet waits to be
    /// placed by hand once — the one answer the file's checker gives too.
    /// </summary>
    public const bool PlacementByBboxBuilt = GeoreferencedMapPlacementSupport.BboxBuilt;

    /// <summary>The writer of <paramref name="role"/>, or null when this server has none.</summary>
    public ISlotWriter? WriterOf(PipelineSlotRole role) => writers.FirstOrDefault(w => w.Role == role);

    /// <summary>
    /// The facts for a publication of <paramref name="release"/> covering <paramref name="targets"/>
    /// by <paramref name="publisher"/>, held to the caves <paramref name="covered"/> — the release's
    /// and the publication's lists, or, before there is a publication, what its list would be. With
    /// <paramref name="forUpdate"/> each slot's thing is locked for the rest of the caller's
    /// transaction as it is read.
    /// </summary>
    public async Task<PublishFacts> ReadAsync(
        PipelineProject project,
        ReleaseManifest release,
        IReadOnlyList<string> targets,
        IReadOnlyCollection<Guid> covered,
        AccessContext publisher,
        bool automatic,
        bool forUpdate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(covered);

        var live = await PipelinePublications.LiveAsync(db, project.Id, ct);
        var liveSlots = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == project.Id && s.RetiredAt == null)
            .OrderBy(s => s.TargetId).ThenBy(s => s.OutputId).ThenBy(s => s.Role)
            .ToListAsync(ct);

        var targetFacts = new List<TargetFacts>();
        foreach (var targetId in targets)
        {
            var caveId = await PipelineCaves.CaveOfTargetAsync(db, project, targetId, ct);

            // Read through the ordinary filters: a cave in the bin is as good as gone for publishing.
            var cave = caveId is { } id
                ? await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id && f.Kind == FeatureKind.Cave, ct)
                : null;
            if (cave is null)
            {
                targetFacts.Add(new TargetFacts(
                    targetId, null, false, false, false, live.TryGetValue(targetId, out var gone) ? gone.ReleaseNumber : null,
                    null, HeldBy.Nobody, null, HeldBy.Nobody, new Dictionary<SurveyModelKind, HeldBy>()));
                continue;
            }

            var record = await db.Caves.AsNoTracking().Where(c => c.Id == cave.Id)
                .Select(c => new { c.SurveyedLength, c.Depth })
                .FirstOrDefaultAsync(ct);
            var length = (double?)record?.SurveyedLength;
            var depth = (double?)record?.Depth;
            release.Figures.TryGetValue(targetId, out var figures);
            targetFacts.Add(new TargetFacts(
                targetId,
                cave.Id,
                cave.IsProtectedEffective,
                (await access.DecideAsync(publisher, AccessAction.Write, cave, ct)).Allowed,
                figures?.Georeferenced ?? false,
                live.TryGetValue(targetId, out var standing) ? standing.ReleaseNumber : null,
                length,
                await RecordWrittenByAsync(project, cave.Id, "length", length, publisher, ct),
                depth,
                await RecordWrittenByAsync(project, cave.Id, "depth", depth, publisher, ct),
                new Dictionary<SurveyModelKind, HeldBy>
                {
                    [SurveyModelKind.LinePlot] = await MarkHeldByAsync(project, cave.Id, liveSlots, publisher, ct),
                },
                PowersIn(publisher, cave)));
        }

        var slots = new List<SlotFacts>();
        foreach (var slot in liveSlots.Where(s => targets.Contains(s.TargetId, StringComparer.Ordinal)))
        {
            var read = WriterOf(slot.Role) is { } writer
                ? await writer.FactsAsync(slot, forUpdate, ct)
                : new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, slot.Role, null, null, slot.LastSha256, false);
            slots.Add(read with { CaveId = slot.CaveFeatureId });
        }

        // Each target's cave decides what may be created in it; where none does, only a right across
        // the installation counts, never one through whichever club came first.
        var powers = PowersIn(publisher, cave: null);

        var publishedAutomatically = automatic && project.AutoPublishSince is { } since
            && await db.PipelinePublications.AnyAsync(
                p => p.PipelineProjectId == project.Id
                    && p.Mode == PipelinePublicationMode.Automatic
                    && p.Status == PipelinePublicationStatus.Applied
                    && p.CreatedAt >= since,
                ct);
        // A release of sources alone writes the link's own cave whatever targets it has, which is none.
        var archiveCaveWritable = release.ArchiveOnly
            && await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId && f.Kind == FeatureKind.Cave, ct) is { } linkCave
            && (await access.DecideAsync(publisher, AccessAction.Write, linkCave, ct)).Allowed;

        // Read as the layer writer reads it, so the plan withholds what the writer would refuse.
        var protectedCovered = await VectorLayerSlotWriter.ProtectedAsync(db, protection, covered, ct);
        return new PublishFacts(
            targetFacts,
            powers,
            slots,
            new PublishSettings(PlacementByBboxBuilt, automatic, publishedAutomatically),
            archiveCaveWritable,
            protectedCovered,
            LayerFileProblems(release, targets));
    }

    /// <summary>
    /// What keeps a file of the release off the map, for each shapefile it would make a layer of. A
    /// file the build store no longer holds is passed over: staging says that of any file.
    /// </summary>
    private Dictionary<string, string> LayerFileProblems(ReleaseManifest release, IReadOnlyList<string> targets)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var output in release.Outputs.Where(o =>
            targets.Contains(o.TargetId, StringComparer.Ordinal)
            && PublishPlanner.RolesOf(o.Publish).Contains(PipelineSlotRole.VectorLayer)
            && PublishPlanner.LayerFormatOf(o.Path) == GeofileFormat.Shapefile))
        {
            if (buildStore.Exists(output.Sha256) && shapefiles.Check(buildStore.BlobPath(output.Sha256)) is { } problem)
            {
                problems[output.Sha256] = VectorLayerSlotWriter.CodeOf(problem);
            }
        }

        return problems;
    }

    /// <summary>What the publisher may create in <paramref name="cave"/>, or across the installation when it is null, with a writer for it here.</summary>
    private PublisherPowers PowersIn(AccessContext publisher, Feature? cave) => new(
        MayCreate(publisher, AccessDomain.Documents, cave) && WriterOf(PipelineSlotRole.Document) is not null,
        MayCreate(publisher, AccessDomain.GeoreferencedMaps, cave) && WriterOf(PipelineSlotRole.MapSheet) is not null,
        MayCreate(publisher, AccessDomain.Geofiles, cave) && WriterOf(PipelineSlotRole.VectorLayer) is not null);

    private static bool MayCreate(AccessContext publisher, AccessDomain domain, Feature? cave) =>
        CreateRules.MayCreate(publisher, domain)
        || (cave?.CavingGroupId is { } club && CreateRules.MayCreate(publisher, domain, club));

    /// <summary>
    /// Who holds the cave's current line plot: nobody; a model one of this link's live slots names;
    /// one another repository's slot names — by name only when the publisher may see that link; or
    /// one a person chose.
    /// </summary>
    private async Task<HeldBy> MarkHeldByAsync(
        PipelineProject project, Guid caveId, IReadOnlyList<PipelineSlot> ownSlots, AccessContext publisher, CancellationToken ct)
    {
        if (await SurveyModelCurrency.HolderAsync(db, caveId, SurveyModelFormat.Lox, ct) is not { } holder)
        {
            return HeldBy.Nobody;
        }

        if (ownSlots.FirstOrDefault(s => s.SurveyModelId == holder) is { } own)
        {
            return new HeldBy(Holder.ThisLink, SlotId: own.Id);
        }

        var other = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.SurveyModelId == holder && s.RetiredAt == null && s.PipelineProjectId != project.Id)
            .Select(s => s.PipelineProjectId)
            .FirstOrDefaultAsync(ct);
        return other == Guid.Empty ? new HeldBy(Holder.Person) : new HeldBy(Holder.OtherRepository, await NameIfSeenAsync(other, publisher, ct));
    }

    /// <summary>
    /// Who wrote what a field of the cave's record holds now: nobody when it is empty; the newest
    /// applied publication of a link over the cave whose result wrote this very value; else a person.
    /// </summary>
    private async Task<HeldBy> RecordWrittenByAsync(
        PipelineProject project, Guid caveId, string field, double? value, AccessContext publisher, CancellationToken ct)
    {
        if (value is not { } held)
        {
            return HeldBy.Nobody;
        }

        // Only the publications whose result names this field of this cave, newest first, however many
        // others came between: one that drew only writes no entry, and a window over all of them would
        // take a figure a repository wrote long ago for a person's. A withheld entry names the field
        // too, so they are read a page at a time until one that wrote it.
        var marker = JsonSerializer.Serialize(new { caveRecord = new[] { new { cave = caveId, field } } });
        const int Page = 20;
        for (var skip = 0; ; skip += Page)
        {
            var naming = await db.PipelinePublications.AsNoTracking()
                .Where(p => p.Status == PipelinePublicationStatus.Applied
                    && p.CoveredCaves.Contains(caveId)
                    && EF.Functions.JsonContains(p.Result, marker))
                .OrderByDescending(p => p.FinishedAt).ThenByDescending(p => p.Id)
                .Select(p => new { p.PipelineProjectId, p.Result })
                .Skip(skip)
                .Take(Page)
                .ToListAsync(ct);
            foreach (var publication in naming)
            {
                var wrote = PublicationResult.Parse(publication.Result).CaveRecord
                    .FirstOrDefault(c => c.Cave == caveId && c.Field == field && c.Code is null);
                if (wrote is null)
                {
                    continue;
                }

                if (wrote.New is not { } written || Math.Abs(written - held) > 0.005)
                {
                    return new HeldBy(Holder.Person);
                }

                return publication.PipelineProjectId == project.Id
                    ? new HeldBy(Holder.ThisLink)
                    : new HeldBy(Holder.OtherRepository, await NameIfSeenAsync(publication.PipelineProjectId, publisher, ct));
            }

            if (naming.Count < Page)
            {
                return new HeldBy(Holder.Person);
            }
        }
    }

    /// <summary>Another link's name, when the publisher places its caves and may see it; else null.</summary>
    private async Task<string?> NameIfSeenAsync(Guid projectId, AccessContext publisher, CancellationToken ct)
    {
        var other = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (other is null)
        {
            return null;
        }

        foreach (var caveId in await PipelineCaves.CoveredAsync(db, other, ct))
        {
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct);
            if (cave is null || !await SurveyModelVisibility.VisibleAsync(access, protection, publisher, cave, ct))
            {
                return null;
            }
        }

        return (await access.DecideAsync(publisher, AccessAction.Read, other, ct)).Allowed ? other.Name : null;
    }
}
