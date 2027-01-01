// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes a release's plan into the cave's map sheet: makes the sheet at the first publication, and
/// draws the same sheet from the new plan at every later one, through the service the sheet's own
/// upload and replace routes use.
/// </summary>
/// <remarks>
/// <para>
/// A sheet made here belongs to the publisher, is tied to the cave and takes the cave's audience —
/// a public cave's gives every signed-in account, never visitors — and the cave's club only where the
/// publisher may bind to it. A sheet tied to a cave whose location is protected is shown to nobody who
/// may not place the cave exactly, on any route, which is the sheet feature's own rule. A plan of an open
/// cave may draw a protected neighbour the repository covers as well, so the same is asked of every cave it
/// may draw (<see cref="GeoreferencedMap.BuildCaves"/>), written here in the save that makes the sheet and
/// again at every publication.
/// </para>
/// <para>
/// The tie is set again at every publication. Somebody with Write on the sheet can clear it through the
/// sheet's own route; a publication that then drew a protected cave's new plan into an untied sheet
/// would put it on the map for the sheet's whole audience.
/// </para>
/// </remarks>
public sealed class MapSheetSlotWriter(
    SilexGisDbContext db, GeoreferencedMapSources sources, FeatureProtection protection) : ISlotWriter
{
    /// <summary>What a sheet's name holds; a longer title is cut, as an upload's name is.</summary>
    private const int MaxNameLength = 200;

    public PipelineSlotRole Role => PipelineSlotRole.MapSheet;

    public async Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        var map = slot.GeoreferencedMapId is { } id ? await SheetAsync(id, forUpdate, ct) : null;
        if (map is null)
        {
            return new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, Role, null, null, slot.LastSha256, Busy: false);
        }

        // The file the sheet is drawn from now, whoever put it there: a source replaced by hand is a
        // change the next publication replaces, never "unchanged".
        var current = map.SourceFileId is { } sourceFileId
            ? await db.StoredFiles.AsNoTracking()
                .Where(f => f.Id == sourceFileId).Select(f => f.Sha256).FirstOrDefaultAsync(ct)
            : null;
        return new SlotFacts(
            slot.Id,
            slot.TargetId,
            slot.OutputId,
            Role,
            map.Id,
            current,
            slot.LastSha256,
            Busy: map.Status is RasterStatus.Uploaded or RasterStatus.Processing);
    }

    public async Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        var drawn = await SlotCaves.ToWriteAsync(db, protection, write, ct);
        var content = write.Files.Count > 0 ? write.Files[0] : throw new InvalidOperationException("A sheet is written from one file.");
        return write.Kind switch
        {
            PublishActionKind.Create => await CreateAsync(write, content, drawn, ct),
            PublishActionKind.Update => await UpdateAsync(write, content, ct),
            _ => throw new InvalidOperationException($"A sheet is not written for a {write.Kind} action."),
        };
    }

    public async Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, IReadOnlyCollection<Guid> coveredCaves, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(cave);
        if (slot.GeoreferencedMapId is not { } id
            || await db.GeoreferencedMaps.FirstOrDefaultAsync(m => m.Id == id, ct) is not { } map)
        {
            return new SlotNotes();
        }

        SlotCaves.Mark(map, await SlotCaves.DrawnAsync(db, slot.PipelineProjectId, [cave.Id, .. coveredCaves], ct));
        if (map.CaveFeatureId == cave.Id)
        {
            return new SlotNotes();
        }

        map.CaveFeatureId = cave.Id;
        return new SlotNotes(TieRestored: true);
    }

    private async Task<SlotWritten> CreateAsync(SlotWrite write, StoredContent content, IReadOnlyList<Guid> drawn, CancellationToken ct)
    {
        var cave = write.Cave;
        var publisher = write.Publisher;
        var visibility = PipelineProjectRules.AudienceFromCave(cave.Visibility);
        var club = cave.CavingGroupId is { } group
            && CavingGroupBindingRules.MayBind(publisher, AccessDomain.GeoreferencedMaps, group)
            && CreateRules.MayCreate(publisher, AccessDomain.GeoreferencedMaps, group)
                ? group
                : (Guid?)null;
        if (club is null)
        {
            if (!CreateRules.MayCreate(publisher, AccessDomain.GeoreferencedMaps))
            {
                throw new SlotRefused(PublishCodes.CreateForbidden);
            }

            // A club's audience without the club would admit nobody but the owner; say so plainly.
            if (visibility == Visibility.CavingGroup)
            {
                visibility = Visibility.Private;
            }
        }

        var map = await sources.CreateAsync(
            new NewMapSource(content, NameOf(write.Output), publisher.UserId, MapKind.CaveMap, cave.Id, club, visibility, BuildCaves: drawn),
            ct);
        return new SlotWritten(map.Id, map.SourceFileId, new SlotNotes());
    }

    private async Task<SlotWritten> UpdateAsync(SlotWrite write, StoredContent content, CancellationToken ct)
    {
        if (write.Slot?.GeoreferencedMapId is not { } id
            || await db.GeoreferencedMaps.FirstOrDefaultAsync(m => m.Id == id, ct) is not { } map)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }

        try
        {
            var replaced = await sources.ReplaceAsync(map, content, write.Publisher.UserId, supplied: null, ct);
            return new SlotWritten(map.Id, replaced.File.Id, new SlotNotes());
        }
        catch (MapSourceRefused refusal)
        {
            throw new SlotRefused(
                refusal.Code == GeoreferencedMapSources.BusyCode ? PublishCodes.EntityBusy : PublishCodes.ChangedMeanwhile,
                refusal.Message);
        }
    }

    /// <summary>The sheet, locked for the caller's transaction when asked; null when it is gone.</summary>
    private async Task<GeoreferencedMap?> SheetAsync(Guid id, bool forUpdate, CancellationToken ct)
    {
        if (forUpdate)
        {
            await GeoreferencedMapSql.LockAsync(db, id, ct);
        }

        return await db.GeoreferencedMaps.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
    }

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
