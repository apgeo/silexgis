// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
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
public sealed class PublishFactsReader(SilexGisDbContext db, IAccessService access, FeatureProtection protection, IEnumerable<ISlotWriter> writers)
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
    /// by <paramref name="publisher"/>. With <paramref name="forUpdate"/> each slot's thing is locked
    /// for the rest of the caller's transaction as it is read.
    /// </summary>
    public async Task<PublishFacts> ReadAsync(
        PipelineProject project,
        ReleaseManifest release,
        IReadOnlyList<string> targets,
        AccessContext publisher,
        bool automatic,
        bool forUpdate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(release);

        var live = await PipelinePublications.LiveAsync(db, project.Id, ct);
        var liveSlots = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == project.Id && s.RetiredAt == null)
            .OrderBy(s => s.TargetId).ThenBy(s => s.OutputId).ThenBy(s => s.Role)
            .ToListAsync(ct);

        var targetFacts = new List<TargetFacts>();
        var caves = new Dictionary<Guid, Feature>();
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

            caves[cave.Id] = cave;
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
                }));
        }

        var slots = new List<SlotFacts>();
        foreach (var slot in liveSlots.Where(s => targets.Contains(s.TargetId, StringComparer.Ordinal)))
        {
            slots.Add(WriterOf(slot.Role) is { } writer
                ? await writer.FactsAsync(slot, forUpdate, ct)
                : new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, slot.Role, null, null, slot.LastSha256, false));
        }

        var anyCave = caves.Values.FirstOrDefault();
        var powers = new PublisherPowers(
            MayCreate(publisher, AccessDomain.Documents, anyCave) && WriterOf(PipelineSlotRole.Document) is not null,
            MayCreate(publisher, AccessDomain.GeoreferencedMaps, anyCave) && WriterOf(PipelineSlotRole.MapSheet) is not null,
            MayCreate(publisher, AccessDomain.Geofiles, anyCave) && WriterOf(PipelineSlotRole.VectorLayer) is not null);

        var publishedAutomatically = automatic && project.AutoPublishSince is { } since
            && await db.PipelinePublications.AnyAsync(
                p => p.PipelineProjectId == project.Id
                    && p.Mode == PipelinePublicationMode.Automatic
                    && p.Status == PipelinePublicationStatus.Applied
                    && p.CreatedAt >= since,
                ct);
        return new PublishFacts(targetFacts, powers, slots, new PublishSettings(PlacementByBboxBuilt, automatic, publishedAutomatically));
    }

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

        if (ownSlots.Any(s => s.SurveyModelId == holder))
        {
            return new HeldBy(Holder.ThisLink);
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

        var recent = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.Status == PipelinePublicationStatus.Applied && p.CoveredCaves.Contains(caveId))
            .OrderByDescending(p => p.FinishedAt)
            .Select(p => new { p.PipelineProjectId, p.Result })
            .Take(20)
            .ToListAsync(ct);
        foreach (var publication in recent)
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

        return new HeldBy(Holder.Person);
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
