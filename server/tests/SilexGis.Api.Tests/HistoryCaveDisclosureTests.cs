// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Tests;

/// <summary>
/// A history timeline is opened on the strength of reading the thing it is about, and its rows name
/// other things: the cave a layer used to belong to, the cave an entrance opens into, the document
/// that was hung on a trip. Whatever the timeline is reached through, it names a cave only to
/// somebody who may read that cave, and a document only to somebody the document itself is shown to.
/// </summary>
/// <remarks>
/// Every absence is paired with the owner being told the same thing by the same request, so that a
/// row that was never written, or a page that was never served, cannot pass for one kept back. Each
/// check reads the whole answer as text: where in it the name turned up makes no difference to
/// somebody who reads it.
/// </remarks>
public sealed class HistoryCaveDisclosureTests(PostgresFixture postgres)
    : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private CaveDenyWorld world = null!;

    public async ValueTask InitializeAsync() => world = await CaveDenyWorld.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => world.Dispose();

    /// <summary>The kinds that have no timeline of their own; every other kind is served one.</summary>
    private static readonly AttachedEntityType[] Unserved =
    [
        AttachedEntityType.Document, AttachedEntityType.SurveyModel, AttachedEntityType.Caver,
        AttachedEntityType.Cabinet, AttachedEntityType.Comment, AttachedEntityType.Album,
        AttachedEntityType.Checklist, AttachedEntityType.TripRecording, AttachedEntityType.TripRecordingPoint,
    ];

    /// <summary>Everything a timeline can be asked of: read off the kinds themselves, so a new one has to be placed here.</summary>
    public static TheoryData<string> EveryKind() =>
        [FeatureAudit.RootName, .. Enum.GetValues<AttachedEntityType>().Select(t => t.ToString())];

    /// <summary>
    /// A report naming the cave kept from the reader, hung on each kind of thing they may read. The
    /// list of what hangs there leaves it out whole, and so must the rows that say it was hung,
    /// recaptioned and taken off — the caption says which cave it is about.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task What_hangs_on_a_thing_is_named_by_its_timeline_only_to_whom_the_document_is_shown(string kind)
    {
        var type = kind == FeatureAudit.RootName ? (AttachedEntityType?)null : Enum.Parse<AttachedEntityType>(kind);
        var subject = type is { } t ? await ReadableByEveryAccountAsync(t) : world.OtherCave;

        if (type is { } unserved && Unserved.Contains(unserved))
        {
            foreach (var client in new[] { world.Owner, world.DeniedViewer })
            {
                (await client.GetAsync(Timeline(kind, subject))).StatusCode.ShouldBe(HttpStatusCode.NotFound, kind);
            }

            return;
        }

        var trip = await world.TripAsync("Invented trip into the kept cave", world.Cave);
        var report = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        var plain = await world.StoredDocumentAsync("packing-list");
        string[] kept = ["kept-first-caption", "kept-second-caption", "kept-removed-caption"];
        await HangAsync(type, subject, plain.FileId, "open-caption");
        var hung = await HangAsync(type, subject, report.FileId, kept[0]);
        await world.DbAsync(async db =>
        {
            (await db.Attachments.SingleAsync(a => a.Id == hung)).Caption = kept[1];
            await db.SaveChangesAsync();
        });
        var removed = await HangAsync(type, subject, report.FileId, kept[2]);
        await world.DbAsync(async db =>
        {
            db.Attachments.Remove(await db.Attachments.SingleAsync(a => a.Id == removed));
            await db.SaveChangesAsync();
        });

        var told = await TextAsync(world.Owner, kind, subject);
        var reader = await TextAsync(world.DeniedViewer, kind, subject);

        told.ShouldContain(report.FileId.ToString());
        foreach (var caption in kept)
        {
            told.ShouldContain(caption);
            reader.ShouldNotContain(caption, Case.Insensitive, kind);
        }

        reader.ShouldNotContain(report.FileId.ToString(), Case.Insensitive, kind);

        // The rest of the trail is still theirs: only what names the kept document is taken out.
        reader.ShouldContain("open-caption");
        reader.ShouldContain(plain.FileId.ToString());
    }

    public enum Kept
    {
        /// <summary>A cave every account may read, denied to this one by name.</summary>
        Denied,

        /// <summary>A cave nobody but its owner may read; no location is protected.</summary>
        Private,

        /// <summary>A cave the reader may open and may not place.</summary>
        Unplaced,
    }

    /// <summary>
    /// A layer or a map sheet tied to a cave is not shown to who may not have that cave. Once it is
    /// untied it is shown again, and its timeline still says which cave it was tied to.
    /// </summary>
    [Theory]
    [InlineData(AttachedEntityType.Geofile, Kept.Denied)]
    [InlineData(AttachedEntityType.Geofile, Kept.Private)]
    [InlineData(AttachedEntityType.Geofile, Kept.Unplaced)]
    [InlineData(AttachedEntityType.GeoreferencedMap, Kept.Denied)]
    [InlineData(AttachedEntityType.GeoreferencedMap, Kept.Private)]
    [InlineData(AttachedEntityType.GeoreferencedMap, Kept.Unplaced)]
    public async Task The_cave_a_layer_or_a_sheet_was_once_tied_to_is_not_named(AttachedEntityType kind, Kept kept)
    {
        var cave = await KeptCaveAsync(kept);
        var subject = await ReadableByEveryAccountAsync(kind);
        await TieAsync(kind, subject, cave);
        await TieAsync(kind, subject, null);
        await TieAsync(kind, subject, world.OtherCave);

        (await TextAsync(world.Owner, kind.ToString(), subject)).ShouldContain(cave.ToString());

        var items = await ItemsAsync(world.DeniedViewer, kind.ToString(), subject);
        var text = string.Join('\n', items.Select(i => i.GetRawText()));
        text.ShouldNotContain(cave.ToString(), Case.Insensitive);

        // Said to be held back, on the two rows that name it, and the tie to the cave they may have is told.
        items.Count(i => Redacted(i).Contains(nameof(Geofile.CaveFeatureId))).ShouldBe(2);
        text.ShouldContain(world.OtherCave.ToString());
    }

    /// <summary>
    /// A part of a cave can be shown to somebody by a rule of its own while the cave is kept from
    /// them. Its page leaves out which cave it is part of; so does its timeline.
    /// </summary>
    [Theory]
    [InlineData("entrance", Kept.Denied)]
    [InlineData("entrance", Kept.Private)]
    [InlineData("survey line", Kept.Denied)]
    public async Task The_cave_a_part_belongs_to_is_not_named_by_the_parts_own_timeline(string part, Kept kept)
    {
        var cave = world.Cave;
        var subject = part == "entrance" ? world.Entrance : await world.SurveyLineOfTheCaveAsync();
        await world.EntryAsync(
            world.DeniedViewerId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read, subject);
        if (kept == Kept.Private)
        {
            await world.DbAsync(async db =>
            {
                await db.AccessEntries.Where(e => e.Effect == AccessEffect.Deny && e.ScopeFeatureId == cave).ExecuteDeleteAsync();
                await db.Features.Where(f => f.Id == cave)
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private));
            });
        }

        (await world.DeniedViewer.GetAsync($"/api/v1/caves/{cave}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var told = await TextAsync(world.Owner, FeatureAudit.RootName, subject);
        told.ShouldContain(cave.ToString());

        var items = await ItemsAsync(world.DeniedViewer, FeatureAudit.RootName, subject);
        items.ShouldNotBeEmpty();
        string.Join('\n', items.Select(i => i.GetRawText())).ShouldNotContain(cave.ToString(), Case.Insensitive);
        items.ShouldContain(i => Redacted(i).Contains(nameof(CaveEntrance.CaveFeatureId)));
    }

    /// <summary>The trip itself: its list of caves is told as its page tells it, and the report filed on it is not named.</summary>
    [Fact]
    public async Task A_trips_timeline_names_neither_the_kept_cave_nor_the_report_about_it()
    {
        var trip = await world.TripAsync("Invented trip into two caves", world.Cave, world.OtherCave);
        var report = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");

        var told = await TextAsync(world.Owner, nameof(TripLog), trip);
        told.ShouldContain(report.FileId.ToString());

        var reader = await TextAsync(world.DeniedViewer, nameof(TripLog), trip);
        reader.ShouldContain("Invented trip into two caves");
        reader.ShouldNotContain(report.FileId.ToString(), Case.Insensitive);
        reader.ShouldNotContain(world.Cave.ToString(), Case.Insensitive);
        reader.ShouldNotContain($"Invented cave {world.Marker}", Case.Insensitive);
    }

    // ---- fixtures ---------------------------------------------------------------------------------

    private async Task<Guid> KeptCaveAsync(Kept kept)
    {
        if (kept == Kept.Denied)
        {
            return world.Cave;
        }

        var cave = await world.CaveAsync($"Invented {kept} cave");
        await world.DbAsync(async db =>
        {
            var row = await db.Features.SingleAsync(f => f.Id == cave);
            row.Visibility = kept == Kept.Private ? Visibility.Private : Visibility.Authenticated;
            row.LocationProtected = kept == Kept.Unplaced;
            row.IsProtectedEffective = kept == Kept.Unplaced;
            await db.SaveChangesAsync();
        });
        (await world.DeniedViewer.GetAsync($"/api/v1/caves/{cave}")).StatusCode
            .ShouldBe(kept == Kept.Private ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        return cave;
    }

    private Task TieAsync(AttachedEntityType kind, Guid subject, Guid? cave) => world.DbAsync(async db =>
    {
        if (kind == AttachedEntityType.Geofile)
        {
            (await db.Geofiles.SingleAsync(g => g.Id == subject)).CaveFeatureId = cave;
        }
        else
        {
            (await db.GeoreferencedMaps.SingleAsync(g => g.Id == subject)).CaveFeatureId = cave;
        }

        await db.SaveChangesAsync();
    });

    private Task<Guid> HangAsync(AttachedEntityType? type, Guid subject, Guid file, string caption) => world.DbAsync(async db =>
    {
        var row = new Attachment
        {
            FileId = file,
            FeatureId = type is null ? subject : null,
            EntityType = type,
            EntityId = type is null ? null : subject,
            Role = AttachmentRole.Document,
            Caption = caption,
        };
        db.Attachments.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    });

    /// <summary>One thing of the kind, the owner's, that the reader may read. Nothing it is made of names a cave.</summary>
    private async Task<Guid> ReadableByEveryAccountAsync(AttachedEntityType kind)
    {
        var name = $"Invented {kind} {world.Marker}";
        var day = new DateOnly(2026, 7, 2);
        switch (kind)
        {
            case AttachedEntityType.TripLog:
                return await world.TripAsync(name);
            case AttachedEntityType.StoredFile:
                return (await world.StoredDocumentAsync("subject")).FileId;
            case AttachedEntityType.Document:
                return (await world.StoredDocumentAsync("subject")).DocumentId;
            case AttachedEntityType.CavingGroup:
                var group = await AddAsync(new CavingGroup { Name = name, Slug = $"invented-{world.Marker}" }, g => g.Id);
                foreach (var reader in new[] { world.OwnerId, world.DeniedViewerId })
                {
                    await world.EntryAsync(reader, AccessEffect.Allow, AccessDomain.CavingGroups, AccessAction.Read, group);
                }

                return group;
            case AttachedEntityType.Geofile:
                var source = await world.StoredDocumentAsync("layer", ".gpx");
                return await AddAsync(
                    new Geofile
                    {
                        Name = name, FileId = source.FileId, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated,
                    },
                    g => g.Id);
            case AttachedEntityType.GeoreferencedMap:
                var picture = await world.StoredDocumentAsync("sheet", ".png");
                return await AddAsync(
                    new GeoreferencedMap
                    {
                        Name = name, FileId = picture.FileId, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated,
                    },
                    g => g.Id);
            case AttachedEntityType.MapView:
                return await AddAsync(
                    new MapView { Name = name, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated }, v => v.Id);
            case AttachedEntityType.Expedition:
                return await AddAsync(
                    new Expedition
                    {
                        Name = name, StartDate = day, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated,
                    },
                    e => e.Id);
            case AttachedEntityType.Event:
                return await AddAsync(
                    new Event
                    {
                        Title = name, StartDate = day, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated,
                    },
                    e => e.Id);
            case AttachedEntityType.Caver:
                return await AddAsync(new Caver { FullName = name }, c => c.Id);
            case AttachedEntityType.Cabinet:
                return await world.DbAsync(async db =>
                {
                    var cabinet = new Cabinet { Name = name };
                    db.Cabinets.Add(cabinet);
                    db.Entry(cabinet).Property("Path").CurrentValue = new LTree($"c{world.Marker}");
                    await db.SaveChangesAsync();
                    return cabinet.Id;
                });
            case AttachedEntityType.Album:
                return await AddAsync(
                    new Album { Title = name, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated }, a => a.Id);
            case AttachedEntityType.Checklist:
                return await AddAsync(
                    new Checklist { Title = name, OwnerUserId = world.OwnerId, Visibility = Visibility.Authenticated }, c => c.Id);
            case AttachedEntityType.SurveyModel:
                var model = await world.StoredDocumentAsync("model");
                return await AddAsync(
                    new SurveyModel
                    {
                        CaveFeatureId = world.OtherCave, Name = name, FileId = model.FileId, Format = SurveyModelFormat.Lox,
                    },
                    m => m.Id);
            case AttachedEntityType.TripRecording:
                return (await RecordingAsync(name)).Id;
            case AttachedEntityType.TripRecordingPoint:
                return (await RecordingAsync(name)).Points.Single().Id;
            case AttachedEntityType.Comment:
                // A reserved name: there is nothing of the kind to make.
                return Guid.CreateVersion7();
            default:
                throw new InvalidOperationException($"{kind} is a new kind: say whether it has a timeline, and make one here.");
        }
    }

    private async Task<TripRecording> RecordingAsync(string title)
    {
        var recording = new TripRecording
        {
            Id = Guid.CreateVersion7(),
            CaveFeatureId = world.OtherCave,
            Title = title,
            StartedAt = DateTimeOffset.UtcNow,
            OwnerUserId = world.OwnerId,
            Visibility = Visibility.Authenticated,
        };
        recording.Points.Add(new TripRecordingPoint
        {
            Id = Guid.CreateVersion7(), RecordingId = recording.Id, PlaceFeatureId = world.Cave, ScannedAt = DateTimeOffset.UtcNow,
        });
        await AddAsync(recording, r => r.Id);
        return recording;
    }

    private Task<Guid> AddAsync<T>(T row, Func<T, Guid> id)
        where T : class => world.DbAsync(async db =>
        {
            db.Add(row);
            await db.SaveChangesAsync();
            return id(row);
        });

    // ---- reading ----------------------------------------------------------------------------------

    private static string Timeline(string kind, Guid subject) =>
        $"/api/v1/history?entityType={JsonNamingPolicy.CamelCase.ConvertName(kind)}&entityId={subject}&pageSize=100";

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client, string kind, Guid subject)
    {
        var page = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync(Timeline(kind, subject)));
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private static async Task<string> TextAsync(HttpClient client, string kind, Guid subject)
    {
        var text = new StringBuilder();
        foreach (var item in await ItemsAsync(client, kind, subject))
        {
            text.AppendLine(item.GetRawText());
        }

        return text.ToString();
    }

    private static List<string?> Redacted(JsonElement item) =>
        [.. item.GetProperty("redactedProperties").EnumerateArray().Select(f => f.GetString())];
}
