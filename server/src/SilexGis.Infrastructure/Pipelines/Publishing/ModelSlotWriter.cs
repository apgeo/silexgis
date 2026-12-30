// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes a release's model into the cave's survey model: at the first publication it takes over the
/// model an earlier build of the same survey made and the cave draws from, or makes a new one; at
/// every later one it gives the same model the new file, through the code a survey upload run again
/// uses.
/// </summary>
/// <remarks>
/// <para>
/// The model keeps its id, so everything that names it — station links, a phone's copy, a viewer's
/// address, the cave's current mark — goes on naming it. Its name, description, placement and
/// estimated-passage settings are a person's and are not touched; its file is replaced and read again.
/// </para>
/// <para>
/// A model taken over is taken away from the survey version that made it, in the same transaction:
/// the version's rows that name the model or its document are cleared. Otherwise that version's
/// clean-up would delete the model — with its centreline and its station links — once it stopped
/// being current, and the version's public link would go on listing a model that now holds whatever
/// was published last.
/// </para>
/// <para>
/// A build's model is never made current by the build: the mark moves here, at a publication that
/// asked for it and was agreed to, or by a person. A Survex model with no such ask takes the mark only
/// when nobody holds it, which is what an upload's Survex model does.
/// </para>
/// </remarks>
public sealed class ModelSlotWriter(SilexGisDbContext db, DocumentWriteService documents, SurveyModelFiles files) : ISlotWriter
{
    /// <summary>What a model's name holds; a longer title is cut.</summary>
    private const int MaxNameLength = 200;

    public PipelineSlotRole Role => PipelineSlotRole.Model;

    public async Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (slot.SurveyModelId is not { } id)
        {
            return Gone(slot);
        }

        if (forUpdate)
        {
            await PipelineSlotSql.LockModelAsync(db, id, ct);
        }

        var model = await db.SurveyModels.AsNoTracking()
            .Where(m => m.Id == id)
            .Select(m => new { m.Id, m.FileId, m.Format, m.SourceEpsg })
            .FirstOrDefaultAsync(ct);
        if (model is null)
        {
            return Gone(slot);
        }

        // The file the model holds now, whoever put it there: a file a person replaced is a change
        // the next publication replaces, never "unchanged".
        var current = await db.StoredFiles.AsNoTracking()
            .Where(f => f.Id == model.FileId)
            .Select(f => f.Sha256)
            .FirstOrDefaultAsync(ct);
        return new SlotFacts(
            slot.Id,
            slot.TargetId,
            slot.OutputId,
            Role,
            model.Id,
            current,
            slot.LastSha256,
            Busy: false,
            HasCoordinateSystem: model.Format == SurveyModelFormat.Lox ? model.SourceEpsg is not null : null);
    }

    public async Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        var content = write.Files.Count > 0 ? write.Files[0] : throw new InvalidOperationException("A model is written from one file.");
        var format = FormatOf(write.Output)
            ?? throw new InvalidOperationException("A model's output is a .lox or a .3d; the file's checks refuse anything else.");
        var place = await PlaceOfAsync(write.Release, write.Output.TargetId, ct);
        return write.Kind switch
        {
            PublishActionKind.Create => await CreateAsync(write, content, format, place, ct),
            PublishActionKind.Update => await UpdateAsync(write, content, place, ct),
            _ => throw new InvalidOperationException($"A model is not written for a {write.Kind} action."),
        };
    }

    /// <summary>
    /// The model takes the publication's survey version, whatever was done to it: a Therion model and
    /// the Survex model of the same compile are each other's companions only while they name the same
    /// version, and a publication that changed only one of them must not part them.
    /// </summary>
    public async Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, IReadOnlyCollection<Guid> coveredCaves, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (version is null || slot.SurveyModelId is not { } id
            || await db.SurveyModels.FirstOrDefaultAsync(m => m.Id == id, ct) is not { } model)
        {
            return new SlotNotes();
        }

        model.SurveyUploadId = version.Id;
        model.CaveSurveyId = version.CaveSurveyId;
        return new SlotNotes();
    }

    private async Task<SlotWritten> CreateAsync(
        SlotWrite write, StoredContent content, SurveyModelFormat format, Place place, CancellationToken ct)
    {
        // The model an earlier build of this very survey made and the cave draws from, still of the
        // same kind of file and written by no other slot: taken over rather than set beside it.
        if (await SurveyModelCurrency.HolderAsync(db, write.Cave.Id, format, ct) is { } holderId
            && await db.SurveyModels.FirstOrDefaultAsync(m => m.Id == holderId, ct) is { } held
            && held.Format == format
            && held.CaveSurveyId == write.Survey.Id
            && !await PipelineSlots.NamesAsync(db, PipelineSlotRole.Model, held.Id, ct))
        {
            var adoptedFrom = held.SurveyUploadId;
            await DetachFromVersionsAsync(held, ct);
            var replaced = await files.ReplaceAsync(held, content, place.Epsg, place.CoordinateSystemUnknown, write.Publisher.UserId, ct);
            await CurrentAsync(write, held, ct);
            await ReadAsync(held, place, againIfReading: true, ct);
            return new SlotWritten(held.Id, replaced.File.Id, new SlotNotes(AdoptedFromVersion: adoptedFrom));
        }

        var stored = documents.Create(content, NameOf(write), write.Publisher.UserId, write.Publisher.UserId);
        // The model's own document reaches nobody but through the model: private, bound to no club,
        // attached to nothing. It arrived with the publication's survey version.
        db.Documents.Local.First(d => d.Id == stored.Version.DocumentId).UploadBatchId = write.Version.UploadBatchId;
        var model = new SurveyModel
        {
            CaveFeatureId = write.Cave.Id,
            Name = NameOf(write),
            FileId = stored.File.Id,
            Format = format,
            CaveSurveyId = write.Survey.Id,
            SurveyUploadId = write.Version.Id,
            IsCurrent = false,
        };
        db.SurveyModels.Add(model);
        await CurrentAsync(write, model, ct);
        await files.QueueReadingAsync(model, place.Epsg, place.CoordinateSystemUnknown, againIfReading: false, ct);
        await ReadAsync(model, place, againIfReading: false, ct);
        return new SlotWritten(model.Id, stored.File.Id, new SlotNotes());
    }

    private async Task<SlotWritten> UpdateAsync(SlotWrite write, StoredContent content, Place place, CancellationToken ct)
    {
        if (write.Slot?.SurveyModelId is not { } id
            || await db.SurveyModels.FirstOrDefaultAsync(m => m.Id == id, ct) is not { } model)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }

        var replaced = await files.ReplaceAsync(model, content, place.Epsg, place.CoordinateSystemUnknown, write.Publisher.UserId, ct);
        await CurrentAsync(write, model, ct);
        await ReadAsync(model, place, againIfReading: true, ct);
        return new SlotWritten(model.Id, replaced.File.Id, new SlotNotes());
    }

    /// <summary>
    /// Takes a model away from every survey version that recorded it as an output: the rows that name
    /// the model or its document keep their name and status and name neither. The version keeps its
    /// sources, its configuration and its log; its page and its public link no longer list the model.
    /// </summary>
    private async Task DetachFromVersionsAsync(SurveyModel model, CancellationToken ct)
    {
        var documentId = await DocumentOfAsync(model.FileId, ct);
        var rows = await db.SurveyUploadFiles
            .Where(f => f.SurveyModelId == model.Id || (documentId != null && f.DocumentId == documentId))
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.SurveyModelId = null;
            row.DocumentId = null;
        }
    }

    /// <summary>
    /// The cave's current mark: moved onto the model when the output asks for it and the publication
    /// was agreed to; for a Survex model that does not ask, taken only when nobody holds it.
    /// </summary>
    private async Task CurrentAsync(SlotWrite write, SurveyModel model, CancellationToken ct)
    {
        if (model.IsCurrent)
        {
            return;
        }

        if (AsksCurrent(write.Output))
        {
            if (write.Publication.Acknowledged.Contains(PublishPowers.CurrentModel, StringComparer.Ordinal))
            {
                await SurveyModelCurrency.MakeCurrentAsync(db, model, ct);
            }

            return;
        }

        if (model.Format == SurveyModelFormat.Survex3d && db.Entry(model).State == EntityState.Added)
        {
            await SurveyModelCurrency.TakeIfUnclaimedAsync(db, model, ct);
        }
    }

    /// <summary>
    /// A Survex model is read only when the release has no Therion model of the same target, as a
    /// survey upload's run reads its Survex model only when it stored no Therion one: read beside
    /// the Therion model it would give the cave a second set of the same stations.
    /// </summary>
    private async Task ReadAsync(SurveyModel model, Place place, bool againIfReading, CancellationToken ct)
    {
        if (model.Format != SurveyModelFormat.Survex3d || place.HasTherionModel)
        {
            return;
        }

        var holdsAReading = await db.SurveyStations.AnyAsync(s => s.SurveyModelId == model.Id, ct);
        if ((await SurveyModelReading.OutstandingAsync(db, ct)).Contains(model.Id))
        {
            return;
        }

        model.SourceEpsg = place.Epsg;
        if (againIfReading && holdsAReading)
        {
            SurveyModelReading.QueueForNewFile(db, model, requestedBy: null);
        }
        else
        {
            SurveyModelReading.QueueFirst(db, model, requestedBy: null);
        }
    }

    private async Task<Guid?> DocumentOfAsync(Guid fileId, CancellationToken ct) =>
        await (
                from file in db.StoredFiles.AsNoTracking()
                where file.Id == fileId
                join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                select (Guid?)version.DocumentId)
            .FirstOrDefaultAsync(ct);

    private SlotFacts Gone(PipelineSlot slot) =>
        new(slot.Id, slot.TargetId, slot.OutputId, Role, null, null, slot.LastSha256, Busy: false);

    /// <summary>A model's kind of file: its catalogue name, else the ending of the path the compile gave it.</summary>
    public static SurveyModelFormat? FormatOf(PipelineReleaseOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var kind = output.Export ?? PublishDefaults.Extension(output.Path).TrimStart('.');
        return kind switch
        {
            "lox" => SurveyModelFormat.Lox,
            "3d" => SurveyModelFormat.Survex3d,
            _ => null,
        };
    }

    private static bool AsksCurrent(PipelineReleaseOutput output)
    {
        using var publish = JsonDocument.Parse(output.Publish);
        return publish.RootElement.TryGetProperty("current", out var current) && current.ValueKind == JsonValueKind.True;
    }

    /// <summary>The output's title as the definition resolved it, else its id.</summary>
    private static string NameOf(SlotWrite write)
    {
        string? title = null;
        using (var publish = JsonDocument.Parse(write.Output.Publish))
        {
            if (publish.RootElement.TryGetProperty("title", out var member) && member.ValueKind == JsonValueKind.String)
            {
                title = member.GetString();
            }
        }

        var name = string.IsNullOrWhiteSpace(title) ? write.Output.OutputId : title.Trim();
        return name.Length <= MaxNameLength ? name : name[..MaxNameLength];
    }

    /// <summary>Where a target's models are placed, as its compile's log said, and whether the release has its Therion model.</summary>
    private sealed record Place(int? Epsg, bool CoordinateSystemUnknown, bool HasTherionModel);

    private async Task<Place> PlaceOfAsync(PipelineRelease release, string targetId, CancellationToken ct)
    {
        int? epsg = null;
        var unknown = false;
        using (var figures = JsonDocument.Parse(release.Figures))
        {
            if (figures.RootElement.ValueKind == JsonValueKind.Object
                && figures.RootElement.TryGetProperty(targetId, out var target) && target.ValueKind == JsonValueKind.Object)
            {
                if (target.TryGetProperty(ReleaseFigures.Epsg, out var code) && code.TryGetInt32(out var value))
                {
                    epsg = value;
                }

                unknown = target.TryGetProperty(ReleaseFigures.CoordinateSystemUnknown, out var flag) && flag.ValueKind == JsonValueKind.True;
            }
        }

        var outputs = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.TargetId == targetId)
            .Select(o => new { o.Export, o.Path, o.Publish })
            .ToListAsync(ct);
        var hasTherionModel = outputs.Any(o =>
            (o.Export == "lox" || PublishDefaults.Extension(o.Path) == ".lox") && PublishingRoles.IsModel(o.Publish));
        return new Place(epsg, unknown, hasTherionModel);
    }
}

/// <summary>What a release's output's resolved <c>publish</c> says it is written into.</summary>
internal static class PublishingRoles
{
    /// <summary>Whether the output goes to the cave's survey model.</summary>
    public static bool IsModel(string publish)
    {
        using var document = JsonDocument.Parse(publish);
        return document.RootElement.TryGetProperty("to", out var to) && to.GetString() == PublishDefaults.Model;
    }

    /// <summary>Whether the output goes to a document of the cave.</summary>
    public static bool IsDocument(string publish)
    {
        using var document = JsonDocument.Parse(publish);
        return document.RootElement.TryGetProperty("to", out var to) && to.GetString() == PublishDefaults.Document;
    }
}
