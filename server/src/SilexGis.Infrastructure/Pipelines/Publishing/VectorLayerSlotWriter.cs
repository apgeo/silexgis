// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes a release's KML or shapefile into a vector layer of the cave: makes the layer at the first publication, and
/// reads the same layer from the new file at every later one, through the service the layer's own
/// upload uses.
/// </summary>
/// <remarks>
/// <para>
/// A layer's features are coordinates — the cave's outline or its passages — so a layer is only ever
/// made of a cave whose location is not protected, and only from a target that has a coordinate system
/// (without one, Therion writes metres where a KML holds degrees, and a shapefile that does not say
/// where its metres are). A shapefile is checked as well: every part a map needs, and a coordinate
/// system it names itself. A cave that is protected now has its
/// output withheld, and a layer made before it was protected is neither replaced nor removed: it stays
/// tied to the cave, and everything that reads a layer withholds it from whoever may not place the cave.
/// </para>
/// <para>
/// Protection is read from each cave's own flag and its ancestry, not from the derived column alone, so
/// a layer is not made in the moment that column lags behind a change. And it is read of every cave the
/// repository covers, not of the target's alone: a repository that holds the fixed points of several
/// caves may draw all of them into one target's file — a configuration's own export of the whole system
/// does — and nothing in the file says which cave a shape belongs to. So a repository that covers a
/// protected cave writes no layer at all, for any target.
/// </para>
/// <para>
/// A layer made here belongs to the publisher, takes the cave's audience — a public cave's gives every
/// signed-in account, never visitors — and the cave's club only where the publisher may bind to it.
/// The tie to the cave is set by a publication and by nothing else, and set again at every publication;
/// no route lets a person set or clear it, and this writer does not rely on that staying so.
/// </para>
/// </remarks>
public sealed class VectorLayerSlotWriter(
    SilexGisDbContext db,
    GeofileSources sources,
    FeatureProtection protection,
    ShapefileArchive shapefiles,
    IFileStore fileStore) : ISlotWriter
{
    /// <summary>What a geofile's name holds; a longer title is cut, as an upload's name is.</summary>
    private const int MaxNameLength = 200;

    public PipelineSlotRole Role => PipelineSlotRole.VectorLayer;

    /// <summary>Whether a layer may be written where a cave of this protection is involved, on this server.</summary>
    private static bool MayWriteWith(bool cavesProtected) =>
        !cavesProtected || PublishSettings.VectorLayersOfProtectedCaves;

    public async Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        var layer = slot.GeofileId is { } id ? await LayerAsync(id, forUpdate, ct) : null;
        if (layer is null)
        {
            return new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, Role, null, null, slot.LastSha256, Busy: false);
        }

        // The file the layer reads from now, whoever put it there: a file changed by hand is a change
        // the next publication replaces, never "unchanged".
        var current = await db.StoredFiles.AsNoTracking()
            .Where(f => f.Id == layer.FileId).Select(f => f.Sha256).FirstOrDefaultAsync(ct);

        // The file the pipeline last sent may have been one the layer could not take: what the layer
        // holds then is the file before it, and nobody changed it by hand.
        var last = layer.ReplacementSha256 is not null && layer.ReplacementSha256 == slot.LastSha256 ? current : slot.LastSha256;
        return new SlotFacts(
            slot.Id,
            slot.TargetId,
            slot.OutputId,
            Role,
            layer.Id,
            current,
            last,
            // Busy is what the replace refuses on — an import of the layer queued or running — so the
            // facts and the write cannot disagree about a layer whose status was left behind by a
            // reader that died.
            Busy: await GeodataSql.HasLiveImportAsync(db, layer.Id, ProcessingJobKinds.GeofileImport, ct),
            LayerFormat: layer.Format);
    }

    public async Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (!MayWriteWith(await AnyProtectedAsync([write.Cave.Id], ct)))
        {
            throw new SlotRefused(PublishCodes.CaveProtected, "No vector layer is made of a cave whose location is protected.");
        }

        var covered = write.Release.CoveredCaves.Concat(write.Publication.CoveredCaves)
            .Where(id => id != write.Cave.Id).Distinct().ToList();
        if (!MayWriteWith(await AnyProtectedAsync(covered, ct)))
        {
            throw new SlotRefused(
                PublishCodes.CoveredCaveProtected,
                "No vector layer is made from a repository that also covers a cave whose location is protected.");
        }

        if (!Georeferenced(write.Release, write.Output.TargetId))
        {
            throw new SlotRefused(PublishCodes.NotGeoreferenced, "A vector layer is made only of a survey with a coordinate system.");
        }

        var content = write.Files.Count > 0
            ? write.Files[0] with { Kind = FileKind.Vector }
            : throw new InvalidOperationException("A vector layer is written from one file.");
        var expected = PublishPlanner.LayerFormatOf(write.Output.Path)
            ?? throw new InvalidOperationException($"A vector layer is written from a KML or a shapefile, not '{content.OriginalName}'.");
        if (expected == GeofileFormat.Shapefile && shapefiles.Check(fileStore.GetAbsolutePath(content.StoragePath)) is { } problem)
        {
            throw new SlotRefused(CodeOf(problem), "The shapefile cannot be laid on the map as it is.");
        }

        if (sources.FormatOf(content) != expected)
        {
            throw new InvalidOperationException($"'{content.OriginalName}' is not the {expected} its name says.");
        }

        return write.Kind switch
        {
            PublishActionKind.Create => await CreateAsync(write, content, expected, ct),
            PublishActionKind.Update => await UpdateAsync(write, content, ct),
            _ => throw new InvalidOperationException($"A vector layer is not written for a {write.Kind} action."),
        };
    }

    public async Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(cave);
        if (slot.GeofileId is not { } id
            || await db.Geofiles.FirstOrDefaultAsync(g => g.Id == id, ct) is not { } layer
            || layer.CaveFeatureId == cave.Id)
        {
            return new SlotNotes();
        }

        layer.CaveFeatureId = cave.Id;
        return new SlotNotes(TieRestored: true);
    }

    private async Task<SlotWritten> CreateAsync(SlotWrite write, StoredContent content, GeofileFormat format, CancellationToken ct)
    {
        var cave = write.Cave;
        var publisher = write.Publisher;
        var visibility = PipelineProjectRules.AudienceFromCave(cave.Visibility);
        var club = cave.CavingGroupId is { } group
            && CavingGroupBindingRules.MayBind(publisher, AccessDomain.Geofiles, group)
            && CreateRules.MayCreate(publisher, AccessDomain.Geofiles, group)
                ? group
                : (Guid?)null;
        if (club is null)
        {
            if (!CreateRules.MayCreate(publisher, AccessDomain.Geofiles))
            {
                throw new SlotRefused(PublishCodes.CreateForbidden);
            }

            // A club's audience without the club would admit nobody but the owner; say so plainly.
            if (visibility == Visibility.CavingGroup)
            {
                visibility = Visibility.Private;
            }
        }

        var layer = await sources.CreateAsync(
            new NewGeofile(content, NameOf(write.Output), format, publisher.UserId, cave.Id, club, visibility),
            ct);
        return new SlotWritten(layer.Id, layer.FileId, new SlotNotes());
    }

    private async Task<SlotWritten> UpdateAsync(SlotWrite write, StoredContent content, CancellationToken ct)
    {
        if (write.Slot?.GeofileId is not { } id
            || await db.Geofiles.FirstOrDefaultAsync(g => g.Id == id, ct) is not { } layer)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }

        try
        {
            await sources.ReplaceAsync(layer, content, write.Publisher.UserId, ct);

            // The layer goes on being drawn from the file it holds until the new one has been read, so
            // there is no stored file of this publication to name yet.
            return new SlotWritten(layer.Id, null, new SlotNotes());
        }
        catch (GeofileSourceRefused refusal)
        {
            throw new SlotRefused(
                refusal.Code switch
                {
                    GeofileSources.ImportInProgressCode => PublishCodes.EntityBusy,
                    GeofileSources.FormatChangedCode => PublishCodes.LayerFormatChanged,
                    _ => PublishCodes.ChangedMeanwhile,
                },
                refusal.Message);
        }
    }

    /// <summary>The code an output is withheld with for what is wrong with its shapefile.</summary>
    public static string CodeOf(ShapefileProblem problem) => problem switch
    {
        ShapefileProblem.Incomplete => PublishCodes.ShapefileIncomplete,
        ShapefileProblem.NoCoordinateSystem => PublishCodes.ShapefileNoCoordinateSystem,
        _ => PublishCodes.ShapefileNotAccepted,
    };

    private async Task<bool> AnyProtectedAsync(IReadOnlyCollection<Guid> caves, CancellationToken ct) =>
        (await ProtectedAsync(db, protection, caves, ct)).Count > 0;

    /// <summary>
    /// Of these caves, those that are protected — by its own flag, by an ancestor's, or by the derived
    /// column, whichever says so: the one reading of protection a layer is decided by, here and in the
    /// facts its plan is made from. A cave that no longer exists, purged for good, counts as protected:
    /// nobody places it, and the position of a cave somebody removed is still its position.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ProtectedAsync(
        SilexGisDbContext db, FeatureProtection protection, IReadOnlyCollection<Guid> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(caves);
        if (caves.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = caves.Distinct().ToList();
        var rows = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, f.IsProtectedEffective })
            .ToListAsync(ct);
        var open = await protection.UnprotectedByAncestryIdsAsync([.. rows.Select(r => r.Id)], ct);
        var unprotected = rows.Where(r => !r.IsProtectedEffective && open.Contains(r.Id)).Select(r => r.Id).ToHashSet();
        return ids.Where(id => !unprotected.Contains(id)).ToHashSet();
    }

    /// <summary>The layer, locked for the caller's transaction when asked; null when it is gone.</summary>
    private async Task<Geofile?> LayerAsync(Guid id, bool forUpdate, CancellationToken ct)
    {
        if (forUpdate)
        {
            await GeodataSql.LockGeofileAsync(db, id, ct);
        }

        return await db.Geofiles.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
    }

    /// <summary>
    /// Whether the release's figures say the target's survey has a coordinate system. A release that
    /// does not say is read as not having one: a layer in the wrong units is worse than none.
    /// </summary>
    private static bool Georeferenced(PipelineRelease release, string targetId) =>
        !string.IsNullOrWhiteSpace(release.Figures)
        && JsonSerializer.Deserialize<Dictionary<string, TargetFigures>>(release.Figures, JsonSerializerOptions.Web) is { } figures
        && figures.TryGetValue(targetId, out var target)
        && target.Georeferenced;

    /// <summary>The output's title as the definition resolved it, else its id.</summary>
    private static string NameOf(PipelineReleaseOutput output)
    {
        string? title = null;
        using (var publish = JsonDocument.Parse(output.Publish))
        {
            if (publish.RootElement.TryGetProperty("title", out var member) && member.ValueKind == JsonValueKind.String)
            {
                title = member.GetString();
            }
        }

        var name = string.IsNullOrWhiteSpace(title) ? output.OutputId : title.Trim();
        return name.Length <= MaxNameLength ? name : name[..MaxNameLength];
    }
}
