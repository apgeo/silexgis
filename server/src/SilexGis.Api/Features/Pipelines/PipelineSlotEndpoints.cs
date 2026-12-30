// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// One thing a linked repository's publications write, as the repository's card lists it.
/// </summary>
/// <param name="TargetId">The target whose output it holds.</param>
/// <param name="OutputId">The output.</param>
/// <param name="Role"><c>model</c>, <c>document</c>, <c>map-sheet</c> or <c>vector-layer</c>.</param>
/// <param name="CaveId">The cave it belongs to.</param>
/// <param name="EntityKind"><c>survey-model</c>, <c>document</c>, <c>map-sheet</c> or <c>vector-layer</c>; null when the thing is gone.</param>
/// <param name="EntityId">The thing; null when it is gone or in the bin.</param>
/// <param name="EntityThere">Whether the thing is still there to be written.</param>
/// <param name="LastReleaseNumber">The release whose file a publication last wrote into it.</param>
/// <param name="LastPublicationNumber">That publication.</param>
/// <param name="ChangedByHand">The thing holds another file than the one the pipeline last wrote; the next publication writes over it.</param>
/// <param name="NeedsProtecting">A document of a cave that is protected now and is still wider than private, or still attached to the cave; the next publication narrows it.</param>
/// <param name="Retired">The output left the definition; nothing writes the thing any more.</param>
public sealed record PipelineSlotDto(
    string TargetId,
    string OutputId,
    string Role,
    Guid? CaveId,
    string? EntityKind,
    Guid? EntityId,
    bool EntityThere,
    int? LastReleaseNumber,
    int? LastPublicationNumber,
    bool ChangedByHand,
    bool NeedsProtecting,
    bool Retired);

/// <summary>Which link's publications write a thing, as that thing's own page shows it.</summary>
/// <param name="Slot">The slot; null when no build writes the thing, or the caller may not know which does.</param>
public sealed record PipelineSlotProvenanceDto(PipelineSlotProvenanceSlotDto? Slot);

/// <param name="ProjectId">The link.</param>
/// <param name="ProjectName">Its name.</param>
/// <param name="CaveId">The cave the thing belongs to.</param>
/// <param name="TargetId">The target whose output it holds.</param>
/// <param name="OutputId">The output.</param>
/// <param name="Retired">The output left the definition; nothing writes the thing any more.</param>
/// <param name="LastRelease">The release whose file a publication last wrote into it.</param>
/// <param name="Publications">The newest publications that changed it, at most twenty, newest first.</param>
public sealed record PipelineSlotProvenanceSlotDto(
    Guid ProjectId,
    string ProjectName,
    Guid CaveId,
    string TargetId,
    string OutputId,
    bool Retired,
    int? LastRelease,
    IReadOnlyList<PipelineSlotPublicationDto> Publications)
{
    /// <summary>
    /// Whether a live public share of the link lists the output the thing is written from — so
    /// replacing or deleting it here takes it out of that share as well.
    /// </summary>
    public bool SharedPublicly { get; init; }
}

/// <param name="Number">The publication.</param>
/// <param name="ReleaseNumber">The release it published.</param>
/// <param name="PublishedAt">When it was applied.</param>
/// <param name="Kind"><c>publish</c> or <c>rollback</c>.</param>
public sealed record PipelineSlotPublicationDto(int Number, int ReleaseNumber, DateTimeOffset? PublishedAt, string Kind);

/// <summary>A thing asked about by its kind and id.</summary>
public sealed record PipelineSlotByEntityQuery(
    [property: FromQuery(Name = "kind")] string? Kind,
    [property: FromQuery(Name = "id")] Guid? Id)
{
    public const string SurveyModel = "survey-model";
    public const string Document = "document";
    public const string MapSheet = "map-sheet";
    public const string VectorLayer = "vector-layer";

    public static IReadOnlyList<string> Kinds { get; } = [SurveyModel, Document, MapSheet, VectorLayer];
}

public sealed class PipelineSlotByEntityQueryValidator : AbstractValidator<PipelineSlotByEntityQuery>
{
    public PipelineSlotByEntityQueryValidator()
    {
        RuleFor(x => x.Kind).NotEmpty().Must(k => PipelineSlotByEntityQuery.Kinds.Contains(k))
            .WithMessage("Give the kind as survey-model, document, map-sheet or vector-layer.");
        RuleFor(x => x.Id).NotNull().NotEqual(Guid.Empty);
    }
}

/// <summary>
/// The things a linked repository's publications write: the card's list of a link's slots, and the
/// question a model's, a document's, a sheet's or a layer's page asks — which link writes this?
/// </summary>
internal static class PipelineSlotEndpoints
{
    /// <summary>How many of a slot's publications its thing's page lists.</summary>
    public const int PublicationsListed = 20;

    internal static RouteGroupBuilder MapPipelineSlotEndpoints(this RouteGroupBuilder api)
    {
        api.MapGroup("/pipeline-projects/{projectId:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .MapGet("/slots", SlotsAsync)
            .WithName("listPipelineSlots")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The things a linked repository's publications write — its models, documents, sheets and layers — each with the release last written, whether it was changed by hand since, and whether a protected cave's document still needs narrowing.");
        api.MapGroup("/pipeline-slots")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .MapGet("/by-entity", ByEntityAsync)
            .WithName("getPipelineSlotByEntity")
            .WithValidation<PipelineSlotByEntityQuery>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Which linked repository's publications write a thing the caller reads, with the newest publications that changed it. Null when none does or the caller may not see the repository — the same answer either way.");
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineSlotDto>>, UnauthorizedHttpResult, ProblemHttpResult>> SlotsAsync(
        Guid projectId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IEnumerable<ISlotWriter> writers,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var slots = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == projectId && s.Role != PipelineSlotRole.Download)
            .OrderBy(s => s.TargetId).ThenBy(s => s.OutputId)
            .ToListAsync(ct);

        // A slot of a cave the caller may not place is left out, as that cave would be not found.
        var placed = new Dictionary<Guid, bool> { [link.Cave!.Id] = true };
        foreach (var caveId in slots.Select(s => s.CaveFeatureId).Distinct().Where(id => !placed.ContainsKey(id)))
        {
            placed[caveId] = (await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, caveId, ct)).Problem is null;
        }

        // Nor is a layer the caller is not shown: it may draw caves of earlier publications, which the
        // link covers no more.
        var hidden = await Infrastructure.Geodata.GeofileReads.WithheldIdsAsync(
            db, protection, ctx, [.. slots.Select(s => s.GeofileId).OfType<Guid>().Distinct()], ct);

        var needing = (await PipelineSlots.NeedingProtectionAsync(db, projectId, ct)).ToHashSet();
        var releaseIds = slots.Select(s => s.LastReleaseId).OfType<Guid>().Distinct().ToList();
        var releases = await db.PipelineReleases.AsNoTracking()
            .Where(r => releaseIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Number, ct);
        var publicationIds = slots.Select(s => s.LastPublicationId).OfType<Guid>().Distinct().ToList();
        var publications = await db.PipelinePublications.AsNoTracking()
            .Where(p => publicationIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Number, ct);
        var byRole = writers.GroupBy(w => w.Role).ToDictionary(g => g.Key, g => g.Last());

        var listed = new List<PipelineSlotDto>(slots.Count);
        foreach (var slot in slots.Where(s => placed[s.CaveFeatureId] && !(s.GeofileId is { } layer && hidden.Contains(layer))))
        {
            // What the thing holds now is read by the writer of its kind, which knows where its file
            // is; a kind with no writer here is reported as the slot names it.
            var facts = byRole.TryGetValue(slot.Role, out var writer) ? await writer.FactsAsync(slot, forUpdate: false, ct) : null;
            var entityId = facts is null ? EntityOf(slot) : facts.EntityId;
            listed.Add(new PipelineSlotDto(
                slot.TargetId,
                slot.OutputId,
                PublicationResult.RoleName(slot.Role),
                slot.CaveFeatureId,
                entityId is null ? null : PublicationResult.EntityKindOf(slot.Role),
                entityId,
                entityId is not null,
                slot.LastReleaseId is { } r && releases.TryGetValue(r, out var releaseNumber) ? releaseNumber : null,
                slot.LastPublicationId is { } p && publications.TryGetValue(p, out var publicationNumber) ? publicationNumber : null,
                facts is { EntityThere: true } && facts.LastSha256 is not null
                    && !string.Equals(facts.CurrentSha256, facts.LastSha256, StringComparison.OrdinalIgnoreCase),
                needing.Contains(slot.Id),
                slot.RetiredAt is not null));
        }

        return TypedResults.Ok<IReadOnlyList<PipelineSlotDto>>(listed);
    }

    private static async Task<Results<Ok<PipelineSlotProvenanceDto>, UnauthorizedHttpResult>> ByEntityAsync(
        [AsParameters] PipelineSlotByEntityQuery query,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var none = TypedResults.Ok(new PipelineSlotProvenanceDto(null));
        var role = query.Kind switch
        {
            PipelineSlotByEntityQuery.SurveyModel => PipelineSlotRole.Model,
            PipelineSlotByEntityQuery.Document => PipelineSlotRole.Document,
            PipelineSlotByEntityQuery.MapSheet => PipelineSlotRole.MapSheet,
            _ => PipelineSlotRole.VectorLayer,
        };
        var id = query.Id!.Value;

        // The thing first, through its own read: a caller who does not read it learns nothing of the
        // link that writes it — the same answer as a thing no build writes.
        if (!await ReadsAsync(db, access, protection, ctx, role, id, ct))
        {
            return none;
        }

        var slot = await PipelineSlots.OfEntityAsync(db, role, id, ct);
        if (slot is null)
        {
            return none;
        }

        // Then the link: the floor on its cave and See. A link the caller may not see is no oracle.
        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, slot.PipelineProjectId, PipelineRight.See, ct);
        if (link.Problem is not null
            || (slot.CaveFeatureId != link.Cave!.Id
                && (await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, slot.CaveFeatureId, ct)).Problem is not null))
        {
            return none;
        }

        // A protected cave's document is read as a document by its owner alone; everybody else who may
        // place the cave sees its slot on the repository's card.
        if (role == PipelineSlotRole.Document
            && await db.Features.AsNoTracking().AnyAsync(f => f.Id == slot.CaveFeatureId && f.IsProtectedEffective, ct)
            && !await db.Documents.AsNoTracking().AnyAsync(d => d.Id == id && d.OwnerUserId == ctx.UserId, ct))
        {
            return none;
        }

        // Only the release and the publications the caller may open: each is held to the caves on its own row.
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, link.Value!, ct);
        var last = slot.LastReleaseId is { } releaseId
            ? await db.PipelineReleases.AsNoTracking().Where(r => r.Id == releaseId).Select(r => new { r.Number, r.CoveredCaves }).FirstOrDefaultAsync(ct)
            : null;
        int? lastRelease = last is not null && await floor.OpensAsync(last.CoveredCaves, ct) ? last.Number : null;
        var written = await (
                from row in db.PipelinePublicationOutputs.AsNoTracking()
                where row.PipelineSlotId == slot.Id
                    && (row.Outcome == PipelinePublishOutcome.Created || row.Outcome == PipelinePublishOutcome.Updated)
                join publication in db.PipelinePublications.AsNoTracking() on row.PipelinePublicationId equals publication.Id
                where publication.Status == PipelinePublicationStatus.Applied
                join release in db.PipelineReleases.AsNoTracking() on publication.PipelineReleaseId equals release.Id
                orderby publication.Number descending
                select new { publication.Number, ReleaseNumber = release.Number, publication.FinishedAt, publication.Kind, publication.CoveredCaves })
            .ToListAsync(ct);
        var publications = (await floor.OpenAsync(written, p => p.CoveredCaves, ct)).Take(PublicationsListed).ToList();
        return TypedResults.Ok(new PipelineSlotProvenanceDto(new PipelineSlotProvenanceSlotDto(
            link.Value!.Id,
            link.Value.Name,
            slot.CaveFeatureId,
            slot.TargetId,
            slot.OutputId,
            slot.RetiredAt is not null,
            lastRelease,
            [.. publications.Select(p => new PipelineSlotPublicationDto(
                p.Number, p.ReleaseNumber, p.FinishedAt, p.Kind == PipelinePublicationKind.Rollback ? "rollback" : "publish"))])
        {
            SharedPublicly = await shares.SharedPubliclyAsync(link.Value.Id, slot.TargetId, slot.OutputId, ct),
        }));
    }

    /// <summary>Whether the caller reads the thing, by the read of its own kind.</summary>
    private static async Task<bool> ReadsAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineSlotRole role, Guid id, CancellationToken ct)
    {
        switch (role)
        {
            case PipelineSlotRole.Model:
                var caveId = await db.SurveyModels.AsNoTracking().Where(m => m.Id == id).Select(m => (Guid?)m.CaveFeatureId).FirstOrDefaultAsync(ct);
                var cave = caveId is { } c ? await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == c, ct) : null;
                return cave is not null && await SurveyModelAccess.VisibleAsync(access, protection, ctx, cave, ct);
            case PipelineSlotRole.Document:
                var document = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
                if (document is null)
                {
                    return false;
                }

                var content = await (
                        from version in db.DocumentVersions.AsNoTracking()
                        where version.DocumentId == id && version.IsCurrent
                        join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                        orderby file.CreatedAt
                        select file)
                    .FirstOrDefaultAsync(ct);
                return await DocumentAccessRules.CanReadAsync(db, access, ctx, document, content, ct);
            case PipelineSlotRole.MapSheet:
                return await (await Infrastructure.Geodata.GeoreferencedMapReads.ShownAsync(db, protection, ctx, ct)).AnyAsync(m => m.Id == id, ct);
            default:
                return (await Infrastructure.Geodata.GeofileReads.ShownIdsAsync(db, protection, ctx, [id], ct)).Contains(id);
        }
    }

    private static Guid? EntityOf(PipelineSlot slot) => slot.Role switch
    {
        PipelineSlotRole.Model => slot.SurveyModelId,
        PipelineSlotRole.Document => slot.DocumentId,
        PipelineSlotRole.MapSheet => slot.GeoreferencedMapId,
        PipelineSlotRole.VectorLayer => slot.GeofileId,
        _ => null,
    };
}
