// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>The services the documents part writes through, resolved once per scope.</summary>
public sealed record TestDataDocumentServices(
    DocumentWriteService Documents,
    ContentIntake Intake,
    IFileStore Files,
    IDocumentWriter Docx,
    ISpreadsheetWriter Xlsx,
    AlbumWriteService Albums,
    CabinetWriteService Cabinets);

/// <summary>
/// Writes the documents and media of a run: invented photographs of entrances, passages and the
/// ground above, carrying the camera record a phone writes (so the application places and dates
/// them itself, as for a real upload); written reports, notes, permits and articles as Word, PDF
/// and text files; a sound recording now and then; the details, attachments and comments people add
/// to them; the clubs' cabinets; each camp's album and the set of caves it aimed at. Every file
/// goes through the same intake an upload does, so its type, size, hash, picture facts and text
/// extraction are the application's own.
/// </summary>
public static class TestDataDocumentsWriter
{
    public const int CaveChunk = 25;

    public const string DocumentTypeCode = "testgen_survey_notes";

    private const string DocumentTypeSchema =
        """
        {"type":"object","properties":{
          "cave_name":{"type":"string","title":"Peșteră"},
          "surveyed_length_m":{"type":"number","title":"Lungime cartată (m)","minimum":0},
          "grade":{"type":"string","title":"Grad BCRA","enum":["2","3","4","5","6","X"]}
        }}
        """;

    private static readonly string[] Licences = [PhotoLicences.AllRightsReserved, PhotoLicences.CcBy, PhotoLicences.CcBySa, PhotoLicences.Cc0, PhotoLicences.CcByNc];

    /// <summary>The run's own document type, with a metadata schema; made in a step without the run's transaction (its writer keeps its own).</summary>
    public static async Task<long> EnsureDocumentTypeAsync(SilexGisDbContext db, DocumentTypeWriteService types, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(session);
        var existing = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Code == DocumentTypeCode, ct);
        if (existing is not null)
        {
            return existing.Id;
        }

        var type = await types.CreateAsync(new DocumentTypeInput(
            DocumentTypeCode, "Note de cartare (generate)", "Notele unei echipe de cartare; tip adăugat de generatorul de date de test.", 900, DocumentTypeSchema), ct);
        session.Register(db, "document_types", type.Id);
        session.Count(TestDataSession.CountKind("document_types"));
        await db.SaveChangesAsync(ct);
        return type.Id;
    }

    /// <summary>Each club's cabinet, and in it a shelf for reports; filled as the club's documents are written.</summary>
    public static async Task WriteCabinetsAsync(SilexGisDbContext db, CabinetWriteService cabinets, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cabinets);
        ArgumentNullException.ThrowIfNull(session);
        var taken = (await db.Cabinets.Where(c => c.ParentId == null).Select(c => c.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var club in session.Plan.People.Clubs)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "cabinet", club.Index);
            var name = TestDataCorpusRo.CabinetName(rng, club.Name);
            for (var n = 2; taken.Contains(name); n++)
            {
                name = $"{TestDataCorpusRo.CabinetName(rng, club.Name)} ({n})";
            }

            taken.Add(name);
            var root = await cabinets.CreateAsync(name, $"Arhiva clubului {club.Name}.", null, ct);
            root.DefaultVisibility = Visibility.Authenticated;
            await session.SaveAndRegisterAsync(db, ct);
            var shelf = await cabinets.CreateAsync("Rapoarte de tură", "Rapoartele turelor clubului.", root.Id, ct);
            await session.SaveAndRegisterAsync(db, ct);
            session.ClubCabinets[club.Index] = shelf.Id;
        }
    }

    /// <summary>The photographs, documents and recordings of a chunk of caves, and the comments people left on them.</summary>
    public static async Task WriteCavesAsync(
        SilexGisDbContext db, TestDataDocumentServices services, TestDataSession session, IReadOnlyList<PlannedCave> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(caves);
        var profile = session.Profile.Documents;
        var stored = new List<string>();
        try
        {
            foreach (var cave in caves.Where(c => session.Caves.ContainsKey(c.Index)))
            {
                var rng = TestDataRng.For(session.Profile.Seed, "media", cave.Index);
                var caveId = session.Caves[cave.Index];
                var visits = session.Plan.Activity.Trips.Where(t => t.CaveIndices.Contains(cave.Index) && !t.Future).ToList();
                var club = ClubOf(session, cave);

                // Photographs: more in a long cave, none in some.
                var photos = cave.SurveyedLength is > 500 ? rng.Between(1, profile.PhotosPerCaveMax) : rng.Between(0, Math.Max(1, profile.PhotosPerCaveMax / 2));
                for (var p = 0; p < photos; p++)
                {
                    var visit = visits.Count > 0 ? rng.Pick(visits) : null;
                    var scene = p == 0 ? TestDataPictureScene.Entrance : rng.Chance(0.75) ? TestDataPictureScene.Interior : TestDataPictureScene.Surface;
                    var chamber = scene == TestDataPictureScene.Interior ? TestDataCorpusRo.ChamberName(rng) : null;
                    var entrance = cave.Entrances[0];
                    var day = visit?.Date ?? new DateOnly(rng.Between(2005, 2025), rng.Between(5, 9), rng.Between(1, 28));
                    var facts = new TestDataPictureFacts(
                        scene == TestDataPictureScene.Interior ? null : entrance.Lat + rng.Between(-0.0002, 0.0002),
                        scene == TestDataPictureScene.Interior ? null : entrance.Lon + rng.Between(-0.0002, 0.0002),
                        scene == TestDataPictureScene.Interior ? null : entrance.AltitudeM + rng.Between(-3.0, 3.0),
                        day.ToDateTime(new TimeOnly(rng.Between(9, 17), rng.Between(0, 59))),
                        TestDataPictures.Camera(rng),
                        scene == TestDataPictureScene.Interior ? null : rng.Between(0.0, 359.0));
                    var bytes = TestDataPictures.Jpeg(rng, scene, facts, profile.PhotoWidth);
                    var caption = TestDataCorpusRo.PhotoCaption(rng, cave.Name, chamber);
                    var file = await StoreAsync(services, stored, bytes, $"IMG_{day:yyyyMMdd}_{rng.Between(1000, 9999)}.jpg", "image/jpeg", caption, Owner(session, visit), day, club, ct);
                    var photographer = visit?.Members.Count > 0 ? rng.Pick(visit.Members).CaverIndex : (int?)null;
                    db.PhotoDetails.Add(new PhotoDetails
                    {
                        DocumentId = file.Version.DocumentId,
                        Caption = caption,
                        PhotographerCaverId = photographer is { } ph ? session.Cavers[ph] : null,
                        PhotographerName = photographer is null ? "Arhiva clubului" : null,
                        LicenceCode = rng.Pick(Licences),
                        PlaceName = chamber,
                    });
                    db.Attachments.Add(new Attachment
                    {
                        FileId = file.File.Id,
                        FeatureId = caveId,
                        Role = scene switch { TestDataPictureScene.Entrance => AttachmentRole.PhotoEntrance, TestDataPictureScene.Interior => AttachmentRole.PhotoInterior, _ => AttachmentRole.PhotoSurface },
                        Caption = caption.Length > 500 ? caption[..500] : caption,
                        SortOrder = p,
                        IsPrimary = p == 0,
                        AddedBy = session.OwnerUserId,
                    });
                    if (visit is { Deleted: false } && session.Trips.TryGetValue(visit.Index, out var tripId) && rng.Chance(0.5))
                    {
                        db.Attachments.Add(new Attachment { FileId = file.File.Id, EntityType = AttachedEntityType.TripLog, EntityId = tripId, Role = AttachmentRole.PhotoInterior, AddedBy = session.OwnerUserId });
                    }

                    session.CavePhotos.Add((cave.Index, file.Version.DocumentId, day));
                }

                // Written documents about the cave: notes, articles, permits, a biologist's note.
                var documents = rng.Between(0, profile.DocumentsPerCaveMax);
                for (var d = 0; d < documents; d++)
                {
                    var kind = rng.Pick([TestDataDocumentKind.SurveyNotes, TestDataDocumentKind.Article, TestDataDocumentKind.Permit, TestDataDocumentKind.BiologyNote]);
                    var year = (visits.Count > 0 ? rng.Pick(visits).Date.Year : rng.Between(1990, 2025));
                    var people = visits.SelectMany(v => v.Members).Select(m => session.Plan.People.Cavers[m.CaverIndex].FullName).Distinct().Take(5).ToList();
                    var title = TestDataCorpusRo.DocumentTitle(rng, kind, cave.Name, year);
                    var body = Footer(session, TestDataCorpusRo.DocumentBody(rng, kind, cave.Name, Massif(session, cave), year, people));
                    var (bytes, extension, mime) = kind switch
                    {
                        TestDataDocumentKind.Article or TestDataDocumentKind.Permit => (Pdf(title, body), ".pdf", "application/pdf"),
                        TestDataDocumentKind.SurveyNotes => (services.Docx.Write(Blocks(title, body)), ".docx", services.Docx.ContentType),
                        _ => (Encoding.UTF8.GetBytes($"# {title}\n\n{body}\n"), ".md", "text/markdown"),
                    };
                    var file = await StoreAsync(services, stored, bytes, Tag.Slugify(title) + extension, mime, title, session.OwnerUserId, new DateOnly(year, 6, 1), club, ct);
                    db.Attachments.Add(new Attachment
                    {
                        FileId = file.File.Id,
                        FeatureId = caveId,
                        Role = kind is TestDataDocumentKind.SurveyNotes ? AttachmentRole.SurveyData : AttachmentRole.Document,
                        SortOrder = 100 + d,
                        AddedBy = session.OwnerUserId,
                    });
                    if (club is { } c && session.ClubCabinets.TryGetValue(ClubIndex(session, c), out var shelf))
                    {
                        db.CabinetDocuments.Add(new CabinetDocument { CabinetId = shelf, DocumentId = file.Version.DocumentId });
                    }

                    if (kind is TestDataDocumentKind.SurveyNotes)
                    {
                        session.TypedDocuments.Add((file.Version.DocumentId, cave.Name, cave.SurveyedLength ?? 0, title));
                    }

                    Comments(db, session, rng, file.Version.DocumentId);
                }

                // A recording of water dripping in the largest caves.
                if (cave.SurveyedLength is > 2000 && rng.Chance(0.5))
                {
                    var file = await StoreAsync(services, stored, TestDataPictures.DripWav(rng), $"picaturi-{Tag.Slugify(cave.Name)}.wav", "audio/wav",
                        $"Picături în {cave.Name}", session.OwnerUserId, null, club, ct);
                    db.Attachments.Add(new Attachment { FileId = file.File.Id, FeatureId = caveId, Role = AttachmentRole.Other, Caption = "Înregistrare de sunet", SortOrder = 200, AddedBy = session.OwnerUserId });
                }
            }

            await session.SaveAndRegisterAsync(db, ct);
        }
        catch
        {
            await DeleteAsync(services.Files, stored);
            throw;
        }
    }

    /// <summary>Reports written after some trips, as Word files attached to the trip; the foreign guests' in English.</summary>
    public static async Task WriteTripReportsAsync(
        SilexGisDbContext db, TestDataDocumentServices services, TestDataSession session, IReadOnlyList<PlannedTrip> trips, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(trips);
        var stored = new List<string>();
        try
        {
            foreach (var trip in trips.Where(t => !t.Future && !t.Deleted && session.Trips.ContainsKey(t.Index)))
            {
                var rng = TestDataRng.For(session.Profile.Seed, "trip-report", trip.Index);
                if (!rng.Chance(session.Profile.Documents.TripReportPercent / 100))
                {
                    continue;
                }

                var cave = session.Plan.Caves[trip.CaveIndices[0]];
                var guest = trip.Members.Select(m => session.Plan.People.Cavers[m.CaverIndex]).FirstOrDefault(c => c.ForeignGuest);
                var kind = trip.ExpeditionIndex is null ? TestDataDocumentKind.TripReport : TestDataDocumentKind.ExpeditionReport;
                var title = TestDataCorpusRo.DocumentTitle(rng, kind, cave.Name, trip.Date.Year);
                var people = trip.Members.Select(m => session.Plan.People.Cavers[m.CaverIndex].FullName).ToList();
                var body = guest is not null
                    ? TestDataCorpusRo.EnglishGuestReport(rng, cave.Name, trip.Date.Year)
                    : TestDataCorpusRo.DocumentBody(rng, kind, cave.Name, Massif(session, cave), trip.Date.Year, people);
                var file = await StoreAsync(services, stored, services.Docx.Write(Blocks(title, Footer(session, body))), Tag.Slugify(title) + ".docx",
                    services.Docx.ContentType, title, Owner(session, trip), trip.Date, trip.ClubIndex is { } c ? session.Clubs[c] : null, ct);
                db.Attachments.Add(new Attachment { FileId = file.File.Id, EntityType = AttachedEntityType.TripLog, EntityId = session.Trips[trip.Index], Role = AttachmentRole.Report, AddedBy = session.OwnerUserId });
                Comments(db, session, rng, file.Version.DocumentId);
            }

            await session.SaveAndRegisterAsync(db, ct);
        }
        catch
        {
            await DeleteAsync(services.Files, stored);
            throw;
        }
    }

    /// <summary>
    /// Each camp's album of the photographs taken in its massif during its days, with a cover; the
    /// set of caves it aimed at; and each club's equipment inventory as a spreadsheet in its cabinet.
    /// Only on an installation that held nothing but generated data is one album shared by link.
    /// </summary>
    public static async Task WriteCollectionsAsync(
        SilexGisDbContext db, TestDataDocumentServices services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        // One album is shared by link, and only where nothing but generated data is.
        var shared = session.AlongsideExistingData;
        var takenSets = (await db.FeatureSets.Select(s => s.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var camp in session.Plan.Activity.Expeditions.Where(e => session.Expeditions.ContainsKey(e.Index)))
        {
            var rng = TestDataRng.For(session.Profile.Seed, "camp-media", camp.Index);
            var inMassif = session.Plan.Caves.Where(c => c.RegionCode == camp.RegionCode && session.Caves.ContainsKey(c.Index)).ToList();
            var photos = session.CavePhotos.Where(p => session.Plan.Caves[p.Cave].RegionCode == camp.RegionCode && p.Day >= camp.Start && p.Day <= camp.End)
                .Select(p => p.Document).Distinct().ToList();
            if (photos.Count == 0 && inMassif.Count > 0)
            {
                // A camp somebody photographed: the album has at least something in it.
                photos = [.. session.CavePhotos.Where(p => session.Plan.Caves[p.Cave].RegionCode == camp.RegionCode).Select(p => p.Document).Take(rng.Between(2, 6))];
            }

            if (photos.Count > 0)
            {
                var album = new Album
                {
                    Title = TestDataCorpusRo.AlbumTitle(rng, camp.Name, camp.Start.Year),
                    Description = Footer(session, "Fotografiile taberei."),
                    OwnerUserId = session.OwnerUserId,
                    CavingGroupId = session.Clubs[camp.ClubIndex],
                    Visibility = camp.Visibility,
                    SubjectEntityType = AttachedEntityType.Expedition,
                    SubjectEntityId = session.Expeditions[camp.Index],
                };
                db.Albums.Add(album);
                await session.SaveAndRegisterAsync(db, ct);
                await services.Albums.AddAsync(album.Id, photos, session.OwnerUserId, ct);
                await db.SaveChangesAsync(ct);
                await services.Albums.SetCoverAsync(album.Id, photos[0], ct);
                if (!shared)
                {
                    db.AlbumShares.Add(new AlbumShare
                    {
                        AlbumId = album.Id,
                        // The token itself is thrown away: a link nobody holds, there to be listed and withdrawn.
                        TokenHash = System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))),
                        Mode = FeatureShareMode.Public,
                        CreatedBy = session.OwnerUserId,
                    });
                    shared = true;
                }
            }

            if (inMassif.Count > 0)
            {
                var name = $"Obiectivele: {camp.Name}";
                var slug = Tag.Slugify(name);
                if (takenSets.Add(slug))
                {
                    var set = new FeatureSet { Name = name.Length > 100 ? name[..100] : name, Slug = slug.Length > 100 ? slug[..100] : slug, Description = "Peșterile pe care tabăra și-a propus să le exploreze." };
                    db.FeatureSets.Add(set);
                    foreach (var cave in inMassif.Take(rng.Between(3, 12)))
                    {
                        db.FeatureSetMembers.Add(new FeatureSetMember { FeatureSetId = set.Id, FeatureId = session.Caves[cave.Index] });
                    }
                }
            }

            await session.SaveAndRegisterAsync(db, ct);
        }

        var stored = new List<string>();
        try
        {
            foreach (var club in session.Plan.People.Clubs.Where(c => session.ClubCabinets.ContainsKey(c.Index)))
            {
                var rng = TestDataRng.For(session.Profile.Seed, "inventory", club.Index);
                var rows = new List<IReadOnlyList<SheetCell>> { new[] { SheetCell.Title("Obiect"), SheetCell.Title("Cantitate"), SheetCell.Title("Stare") } };
                foreach (var item in new[] { "Coardă statică 10,5 mm, 50 m", "Coardă statică 9 mm, 30 m", "Blocator de piept", "Descensor", "Cască", "Lampă frontală", "Plăcuțe de ancorare", "Carabiniere cu siguranță", "Sac de transport", "Trusă de prim ajutor" })
                {
                    rows.Add([SheetCell.Of(item), SheetCell.Of(rng.Between(1, 40)), SheetCell.Of(rng.Pick(["bună", "uzată", "de verificat", "nouă"]))]);
                }

                var title = $"Inventarul echipamentului {club.Name}";
                var file = await StoreAsync(services, stored, services.Xlsx.Write("Inventar", rows), Tag.Slugify(title) + ".xlsx", services.Xlsx.ContentType,
                    title, session.OwnerUserId, TestDataPlanner.LastDay, session.Clubs[club.Index], ct);
                db.CabinetDocuments.Add(new CabinetDocument { CabinetId = session.ClubCabinets[club.Index], DocumentId = file.Version.DocumentId });
            }

            await session.SaveAndRegisterAsync(db, ct);
        }
        catch
        {
            await DeleteAsync(services.Files, stored);
            throw;
        }
    }

    /// <summary>Gives the survey notes the run's own document type, with their metadata checked by its schema as any document's is.</summary>
    public static async Task TypeDocumentsAsync(DocumentWriteService documents, TestDataSession session, long typeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(session);
        foreach (var (document, cave, length, title) in session.TypedDocuments)
        {
            var metadata = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["cave_name"] = cave,
                ["surveyed_length_m"] = (double)length,
                ["grade"] = length > 1000 ? "5" : "4",
            });
            await documents.UpdateAsync(document, new DocumentUpdate(title.Length > 300 ? title[..300] : title, typeId, metadata, Visibility.Authenticated, null), ct);
        }
    }

    /// <summary>An upload batch as the bulk upload leaves one: the run's photographs recorded as the files it stored.</summary>
    public static async Task WriteUploadBatchAsync(SilexGisDbContext db, UploadBatchService batches, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(session);
        var photos = session.CavePhotos.Take(12).ToList();
        if (photos.Count == 0)
        {
            return;
        }

        var batch = await batches.OpenAsync(session.OwnerUserId, UploadSource.Archive, "Fotografii din arhiva clubului (generate)", null, null, "Generatorul de date de test", ct);
        session.Register(db, "upload_batches", batch.Id);
        session.Count(TestDataSession.CountKind("upload_batches"));
        await db.SaveChangesAsync(ct);
        foreach (var (_, document, day) in photos)
        {
            var file = await db.StoredFiles.Join(db.DocumentVersions, f => f.DocumentVersionId, v => v.Id, (f, v) => new { f, v })
                .Where(x => x.v.DocumentId == document && x.v.IsCurrent).Select(x => x.f).FirstAsync(ct);
            await batches.RecordAsync(batch.Id, $"arhiva/{day.Year}/{file.OriginalName}", file.SizeBytes,
                new IngestOutcome(UploadItemOutcome.Stored, DocumentId: document), ct);
            await db.Documents.Where(d => d.Id == document).ExecuteUpdateAsync(s => s.SetProperty(d => d.UploadBatchId, batch.Id), ct);
        }

        await batches.CompleteAsync(batch.Id, null, ct);
    }

    private static void Comments(SilexGisDbContext db, TestDataSession session, TestDataRng rng, Guid document)
    {
        var authors = session.Users.Values.ToList();
        if (authors.Count == 0 || !rng.Chance(0.15))
        {
            return;
        }

        var first = new DocumentComment { DocumentId = document, Body = Body(TestDataCorpusRo.Comment(rng)), AuthorId = rng.Pick(authors) };
        db.DocumentComments.Add(first);
        for (var r = 0; r < rng.Between(0, 2); r++)
        {
            db.DocumentComments.Add(new DocumentComment { DocumentId = document, ParentId = first.Id, Body = Body(TestDataCorpusRo.Comment(rng)), AuthorId = rng.Pick(authors) });
        }

        // Held to the length a comment may have, as a person's is.
        static string Body(string text)
        {
            var body = DocumentCommentRules.Normalize(text) ?? "—";
            return body.Length > 4000 ? body[..4000] : body;
        }
    }

    private static async Task<DocumentFile> StoreAsync(
        TestDataDocumentServices services, List<string> stored, byte[] bytes, string fileName, string mime, string title, Guid owner, DateOnly? date, Guid? club, CancellationToken ct)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var content = await services.Intake.FromStreamAsync(stream, fileName, mime, ct);
        stored.Add(content.StoragePath);
        var file = services.Documents.Create(content, title.Length > 300 ? title[..300] : title, owner, owner, date, club);
        return file;
    }

    private static async Task DeleteAsync(IFileStore files, List<string> stored)
    {
        foreach (var path in stored)
        {
            try
            {
                await files.DeleteAsync(path, CancellationToken.None);
            }
            catch (IOException)
            {
                // The run fails anyway; a file the store will not delete stays where it is.
            }
        }
    }

    private static IReadOnlyList<DocumentBlock> Blocks(string title, string body) =>
        [DocumentBlock.Title(title), .. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(DocumentBlock.Paragraph)];

    /// <summary>A text PDF; its standard font has no ș, ț or ă, so the letters are folded to plain ones in the file.</summary>
    private static byte[] Pdf(string title, string body)
    {
        var lines = new List<string> { Fold(title), string.Empty };
        foreach (var paragraph in body.Split('\n'))
        {
            var words = Fold(paragraph).Split(' ');
            var line = new StringBuilder();
            foreach (var word in words)
            {
                if (line.Length + word.Length > 85)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }

                line.Append(line.Length == 0 ? string.Empty : " ").Append(word);
            }

            lines.Add(line.ToString());
            lines.Add(string.Empty);
        }

        return Persistence.DemoPdf.Build([.. lines.Chunk(40).Select(page => (IReadOnlyList<string>)page)]);
    }

    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c < 128)
            {
                plain.Append(c);
            }
            else if (c is '—' or '–')
            {
                plain.Append('-');
            }
        }

        return plain.ToString();
    }

    private static Guid? ClubOf(TestDataSession session, PlannedCave cave) =>
        cave.ClubIndex is { } c ? session.Clubs[c]
        : session.Plan.People.Clubs.FirstOrDefault(c => c.HomeRegionCode == cave.RegionCode && c.Type != CavingGroupType.Organization) is { } near ? session.Clubs[near.Index]
        : null;

    private static int ClubIndex(TestDataSession session, Guid club) => session.Clubs.First(c => c.Value == club).Key;

    private static Guid Owner(TestDataSession session, PlannedTrip? trip)
    {
        foreach (var member in trip?.Members ?? [])
        {
            if (session.Users.TryGetValue(member.CaverIndex, out var user) && session.Plan.People.Cavers[member.CaverIndex].Account is { Kind: not TestDataAccountKind.Deactivated })
            {
                return user;
            }
        }

        return session.OwnerUserId;
    }

    private static string Massif(TestDataSession session, PlannedCave cave) =>
        session.Plan.Regions.FirstOrDefault(r => r.Region.Code == cave.RegionCode)?.Region.MassifName ?? cave.Region;

    private static string Footer(TestDataSession session, string text) =>
        session.Profile.Marking.DescriptionFooter ? $"{text}\n\n{TestDataTextRo.Footer(session.Profile.Marking.Tag)}" : text;
}
