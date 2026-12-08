// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Domain.Terrain;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// Writes the geodata of a run as people bring it in: map files of every format from their GPS
/// units, a few of them read and left waiting for a reviewer; geological maps of the massifs and a
/// scanned sheet nobody has placed yet; plans of surveyed caves as a phone's map of the cave; the
/// spreadsheets, photographs and phone archives people opened for import and did not finish; and,
/// where the installation can make terrain and has none, a terrain build over a massif. Every file
/// is stored through the upload intake and every piece of later work is queued as an upload queues
/// it, so what the application does with the data is its own.
/// </summary>
public static class TestDataGeodataWriter
{
    private static readonly GeofileFormat[] Formats =
        [GeofileFormat.Gpx, GeofileFormat.Kml, GeofileFormat.GeoJson, GeofileFormat.Csv, GeofileFormat.Gpx, GeofileFormat.Kmz, GeofileFormat.Wkt, GeofileFormat.GeoJson];

    /// <summary>Where generated rasters and archives are put together before they are stored.</summary>
    public static string ScratchDirectory => Path.Combine(Path.GetTempPath(), "silexgis-testdata");

    /// <summary>The map files people uploaded: a day's waypoints at caves, the walk in, and now and then a hole nobody has named.</summary>
    public static async Task WriteGeofilesAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        var documents = services.GetRequiredService<DocumentWriteService>();
        var intake = services.GetRequiredService<ContentIntake>();
        var open = OpenCaves(session);
        if (open.Count == 0)
        {
            return;
        }

        for (var n = 0; n < session.Profile.Geodata.Geofiles; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "geofile", n);
            var first = rng.Pick(open);
            var caves = open.Where(c => c.RegionCode == first.RegionCode).OrderBy(_ => rng.Next(1000)).Take(rng.Between(2, 6)).ToList();
            var day = new DateOnly(rng.Between(2008, TestDataPlanner.LastDay.Year - 1), rng.Between(4, 10), rng.Between(1, 28));
            var waypoints = caves.Select(c => new TestDataWaypoint(
                c.Name, c.Entrances[0].Lat + rng.Between(-0.00004, 0.00004), c.Entrances[0].Lon + rng.Between(-0.00004, 0.00004),
                Math.Round(c.Entrances[0].AltitudeM + rng.Between(-4.0, 4.0), 1), c.IdentificationCode)).ToList();

            // A hole found on the day and not yet in anybody's register: what an import proposes to create.
            if (rng.Chance(0.6))
            {
                var near = caves[0].Entrances[0];
                waypoints.Add(new TestDataWaypoint(
                    session.Pack.Format(session.Phrases.NewShaftWaypoint, rng.Between(1, 40)), near.Lat + rng.Between(-0.004, 0.004), near.Lon + rng.Between(-0.004, 0.004),
                    Math.Round(near.AltitudeM + rng.Between(-30.0, 30.0), 1), session.Phrases.NewShaftNote));
            }

            var start = caves[0].Entrances[0];
            var track = TestDataGeoFiles.ApproachTrack(
                rng, start.Lat - rng.Between(0.006, 0.015), start.Lon - rng.Between(-0.01, 0.01), start.AltitudeM - rng.Between(80.0, 300.0),
                start.Lat, start.Lon, start.AltitudeM, day.ToDateTime(new TimeOnly(rng.Between(7, 10), rng.Between(0, 59)), DateTimeKind.Utc));
            var tracks = new List<TestDataTrack> { new(session.Pack.Format(session.Phrases.ApproachTrack, caves[0].Name), track) };
            var format = Formats[n % Formats.Length];
            var name = $"{Tag.Slugify(Massif(caves[0].RegionCode))}-{day:yyyy-MM-dd}";
            var (bytes, extension, mime) = format switch
            {
                GeofileFormat.Gpx => (Encoding.UTF8.GetBytes(TestDataGeoFiles.Gpx(name, waypoints, tracks)), ".gpx", "application/gpx+xml"),
                GeofileFormat.Kml => (Encoding.UTF8.GetBytes(TestDataGeoFiles.Kml(name, waypoints, tracks)), ".kml", "application/vnd.google-earth.kml+xml"),
                GeofileFormat.Kmz => (TestDataGeoFiles.Kmz(name, waypoints, tracks), ".kmz", "application/vnd.google-earth.kmz"),
                GeofileFormat.GeoJson => (Encoding.UTF8.GetBytes(TestDataGeoFiles.GeoJson(name, waypoints, tracks)), ".geojson", "application/geo+json"),
                GeofileFormat.Csv => (Encoding.UTF8.GetBytes(TestDataGeoFiles.CsvDms(waypoints)), ".csv", "text/csv"),
                _ => (Encoding.UTF8.GetBytes(TestDataGeoFiles.Wkt(waypoints, tracks)), ".wkt", "text/plain"),
            };

            var owner = AccountOwner(session, rng);
            await using var stream = new MemoryStream(bytes, writable: false);
            var content = await intake.FromStreamAsync(stream, name + extension, mime, ct);
            var stored = documents.Create(content with { Kind = FileKind.Vector }, name, owner, owner, day).File;
            var geofile = new Geofile
            {
                Name = name,
                Description = session.Mark(session.Pack.Format(session.Phrases.GeofileDescription, day)),
                FileId = stored.Id,
                Format = format,
                OwnerUserId = owner,
                Visibility = rng.Chance(0.5) ? Visibility.Authenticated : Visibility.Public,
            };
            db.Geofiles.Add(geofile);
            db.ProcessingJobs.Add(Job(ProcessingJobKinds.GeofileImport, new GeofileImportPayload(geofile.Id)));
            await session.SaveAndRegisterAsync(db, ct);
            session.Geofiles.Add((geofile.Id, owner));
        }
    }

    /// <summary>
    /// Imports an account whose uploads are reviewed confirmed and left waiting: the file is read as
    /// the import job reads it, the account's review screen is saved half-way, and its confirmation
    /// is held for a reviewer exactly as the confirmation route holds it.
    /// </summary>
    public static async Task WriteStagedImportsAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        if (session.Profile.Geodata.StagedImports == 0 || session.Geofiles.Count == 0)
        {
            return;
        }

        var reviewed = await ReviewedAccountAsync(db, session, ct);
        if (reviewed is null)
        {
            return;
        }

        var candidates = services.GetRequiredService<ImportCandidateService>();
        var ruleSet = await db.TermRuleSets.AsNoTracking()
            .Where(s => s.Scope == TermRuleScope.Installation && s.IsDefault)
            .FirstOrDefaultAsync(ct);
        var rules = TermRuleSetStore.RulesOf(ruleSet);
        var reader = ActivatorUtilities.CreateInstance<GeofileImportHandler>(services);
        var held = 0;
        foreach (var (geofileId, _) in session.Geofiles.Take(session.Profile.Geodata.StagedImports * 2))
        {
            if (held == session.Profile.Geodata.StagedImports)
            {
                break;
            }

            // The account's own file, read now rather than by the queue: a review is made of what the read found.
            var geofile = await db.Geofiles.FirstAsync(g => g.Id == geofileId, ct);
            geofile.OwnerUserId = reviewed.Value;
            await db.SaveChangesAsync(ct);
            await reader.ExecuteAsync(
                new ProcessingJob { Kind = ProcessingJobKinds.GeofileImport, Payload = Payload(new GeofileImportPayload(geofileId)) }, ct);
            await db.Entry(geofile).ReloadAsync(ct);
            if (geofile.ImportStatus != GeofileImportStatus.Imported)
            {
                continue;
            }

            var options = new ImportOptions { TermRuleSetId = ruleSet?.Id, Visibility = Visibility.Authenticated };
            db.GeofileImportSessions.Add(new GeofileImportSession
            {
                GeofileId = geofileId,
                UserId = reviewed.Value,
                Options = ImportJson.Serialize(options),
                Decisions = ImportJson.Serialize(new Dictionary<string, ImportDecision>()),
            });
            await session.SaveAndRegisterAsync(db, ct);

            var (scanned, _, _) = await candidates.ScanAsync(geofileId, rules, options, ct);
            var selection = scanned.Where(c => c.ProposedKind is not null).Select(c => c.SourceId).ToList();
            var decisions = new Dictionary<long, ImportDecision>();
            var waiting = VectorHeldCandidates.CandidatesOf(
                selection, decisions, scanned.ToDictionary(c => c.SourceId, c => c.SourceName), options.LocationProtected);
            if (waiting.Count == 0)
            {
                continue;
            }

            var batchId = Guid.CreateVersion7();
            var payload = new ImportCommitPayload(
                geofileId, batchId, reviewed.Value, ruleSet?.Id, ImportJson.Serialize(options), ImportJson.Serialize(decisions), selection, ImportBatchMode.Reviewed);
            var batch = new ImportBatch
            {
                Id = batchId,
                Source = ImportSource.VectorFile,
                GeofileId = geofileId,
                TermRuleSetId = ruleSet?.Id,
                TermRuleSetName = ruleSet?.Name,
                ConfirmedByUserId = reviewed.Value,
                Mode = ImportBatchMode.Reviewed,
                Options = payload.Options,
            };
            await HeldFileImport.HoldAsync(db, batch, ImportJson.Serialize(payload), VectorHeldCandidates.Section, waiting, ct);

            // Nothing a run writes is announced: the notices the hold queued for the reviewers are taken back.
            await TestDataGeodataRemoval.RemoveNoticesOfAsync(db, [batch.Id], ct);
            session.Register(db, "import_batches", batch.Id);
            session.Count(TestDataSession.CountKind("import_batches"));
            await db.SaveChangesAsync(ct);
            held++;
        }
    }

    /// <summary>Maps laid over the ground: the massifs' geology as GeoTIFFs, a cave's map sheet to place, a scanned sheet to place.</summary>
    public static async Task WriteMapsAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        var documents = services.GetRequiredService<DocumentWriteService>();
        var intake = services.GetRequiredService<ContentIntake>();
        var count = session.Profile.Geodata.GeoreferencedMaps;
        var surveyed = session.Plan.Caves.Where(c => c.Network is not null && session.Caves.ContainsKey(c.Index) && !c.LocationProtected
            && c.Visibility is Visibility.Public or Visibility.Authenticated).ToList();
        for (var n = 0; n < count; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "map", n);
            var owner = AccountOwner(session, rng);
            byte[] bytes;
            string fileName;
            string mime;
            FileKind kind;
            GeoreferencedMap map;

            // The last two of the set are sheets waiting to be placed; the rest are the massifs' geology.
            var sheet = n >= Math.Max(1, count - 2);
            if (!sheet)
            {
                var region = session.Plan.Regions[n % session.Plan.Regions.Count].Region;
                bytes = TestDataMapPictures.GeologicalGeoTiff(rng, region, ScratchDirectory);
                fileName = $"harta-geologica-{Tag.Slugify(region.MassifName)}.tif";
                (mime, kind) = ("image/tiff", FileKind.Raster);
                map = new GeoreferencedMap
                {
                    Name = session.Pack.Format(session.Phrases.GeologicalMap, region.MassifName),
                    Description = session.Mark(session.Phrases.GeologicalMapDescription),
                    MapKind = MapKind.Geological,
                    OwnerUserId = owner,
                    Visibility = Visibility.Authenticated,
                    Attribution = session.Phrases.GeneratorCredit,
                    FileId = Guid.Empty,
                };
            }
            else if (n == count - 1 && surveyed.Count > 0)
            {
                var cave = rng.Pick(surveyed);
                bytes = TestDataMapPictures.CavePlanPng(cave.Network!);
                fileName = $"plansa-{Tag.Slugify(cave.Name)}.png";
                (mime, kind) = ("image/png", FileKind.Image);
                map = new GeoreferencedMap
                {
                    Name = session.Pack.Format(session.Phrases.CaveSheet, cave.Name),
                    Description = session.Mark(session.Phrases.CaveSheetDescription),
                    MapKind = MapKind.CaveMap,
                    CaveFeatureId = session.Caves[cave.Index],
                    OwnerUserId = owner,
                    Visibility = cave.Visibility,
                    FileId = Guid.Empty,
                };
            }
            else
            {
                bytes = TestDataMapPictures.ScannedSheetPng(rng);
                fileName = $"foaie-topografica-{rng.Between(100, 999)}.png";
                (mime, kind) = ("image/png", FileKind.Image);
                map = new GeoreferencedMap
                {
                    Name = session.Pack.Format(session.Phrases.OldMapSheet, rng.Between(1, 60)),
                    Description = session.Mark(session.Phrases.OldMapSheetDescription),
                    MapKind = MapKind.Topographic,
                    OwnerUserId = owner,
                    Visibility = Visibility.Authenticated,
                    FileId = Guid.Empty,
                };
            }

            await using var stream = new MemoryStream(bytes, writable: false);
            var content = await intake.FromStreamAsync(stream, fileName, mime, ct);
            var stored = documents.Create(content with { MimeType = mime, Kind = kind }, map.Name, owner, owner).File;
            map.FileId = stored.Id;
            if (sheet)
            {
                map.SourceFileId = stored.Id;
                map.SourcePage = 1;
            }

            db.GeoreferencedMaps.Add(map);
            db.ProcessingJobs.Add(sheet
                ? Job(ProcessingJobKinds.MapSheetRender, new MapSheetPayload(map.Id))
                : Job(ProcessingJobKinds.RasterCog, new RasterCogPayload(map.Id)));
            await session.SaveAndRegisterAsync(db, ct);
        }
    }

    /// <summary>The plans of surveyed caves, kept on the cave as a phone keeps a cave's map.</summary>
    public static async Task WriteCavePlansAsync(
        SilexGisDbContext db, IServiceProvider services, TestDataSession session, IReadOnlyList<PlannedCave> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(caves);
        var documents = services.GetRequiredService<DocumentWriteService>();
        var intake = services.GetRequiredService<ContentIntake>();
        foreach (var cave in caves.Where(c => c.Network is not null && session.Caves.ContainsKey(c.Index)))
        {
            var rng = TestDataRng.For(session.Profile.Seed, "plan", cave.Index);
            var owner = AccountOwner(session, rng);
            var title = session.Pack.Format(session.Phrases.CavePlan, cave.Name);
            await using var stream = new MemoryStream(TestDataMapPictures.CavePlanPng(cave.Network!), writable: false);
            var content = await intake.FromStreamAsync(stream, $"plan-{Tag.Slugify(cave.Name)}.png", "image/png", ct);
            var made = documents.Create(content with { Kind = FileKind.Image }, title, owner, owner, cave.Network!.Surveys[^1].Date);
            db.Documents.Local.Single(d => d.Id == made.Version.DocumentId).Visibility = cave.Visibility;
            var caveId = session.Caves[cave.Index];
            db.RasterMaps.Add(new RasterMap
            {
                Id = Guid.CreateVersion7(),
                CaveFeatureId = caveId,
                Title = title,
                MapType = RasterMapType.PlanView,
                DocumentId = made.Version.DocumentId,
                OwnerUserId = owner,
            });
            db.Attachments.Add(new Attachment
            {
                FileId = made.File.Id,
                FeatureId = caveId,
                Role = AttachmentRole.Map2d,
                Caption = title,
                AddedBy = owner,
            });
            await session.SaveAndRegisterAsync(db, ct);
        }
    }

    /// <summary>
    /// Imports people opened and did not finish: a club's trip spreadsheet, a handful of photographs
    /// from a prospecting day, and a phone's archive. Each is a stored file with a saved review.
    /// </summary>
    public static async Task WriteImportSessionsAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        var documents = services.GetRequiredService<DocumentWriteService>();
        var intake = services.GetRequiredService<ContentIntake>();
        var rng = TestDataRng.For(session.Profile.Seed, "import-sessions");
        if (session.Users.Count == 0)
        {
            return;
        }

        async Task<StoredFile> StoreAsync(byte[] bytes, string fileName, string mime, Guid owner, FileKind? kind = null)
        {
            await using var stream = new MemoryStream(bytes, writable: false);
            var content = await intake.FromStreamAsync(stream, fileName, mime, ct);
            return documents.Create(kind is { } k ? content with { Kind = k } : content, Path.GetFileNameWithoutExtension(fileName), owner, owner).File;
        }

        // A club's sheet of past trips, written the way clubs keep them.
        var sheetOwner = AccountOwner(session, rng);
        var sheet = await StoreAsync(Encoding.UTF8.GetBytes(TripSheet(session, rng)), "centralizator-ture.csv", "text/csv", sheetOwner);
        db.TripImportSessions.Add(new TripImportSession
        {
            StoredFileId = sheet.Id,
            UserId = sheetOwner,
            Options = ImportJson.Serialize(new TripImportOptions()),
            Decisions = ImportJson.Serialize(new Dictionary<string, TripImportDecision>()),
        });

        // Photographs of a prospecting day, placed by their own camera record, not yet filed.
        var photoOwner = AccountOwner(session, rng);
        var open = OpenCaves(session);
        var photos = new List<Guid>();
        if (open.Count > 0)
        {
            var near = rng.Pick(open).Entrances[0];
            var day = new DateOnly(TestDataPlanner.LastDay.Year - 1, rng.Between(5, 9), rng.Between(1, 28));
            for (var p = 0; p < 4; p++)
            {
                var facts = new TestDataPictureFacts(
                    near.Lat + rng.Between(-0.003, 0.003), near.Lon + rng.Between(-0.003, 0.003), near.AltitudeM + rng.Between(-20.0, 20.0),
                    day.ToDateTime(new TimeOnly(10 + p, rng.Between(0, 59))), TestDataPictures.Camera(rng), rng.Between(0.0, 359.0));
                var bytes = TestDataPictures.Jpeg(rng, p == 0 ? TestDataPictureScene.Entrance : TestDataPictureScene.Surface, facts, session.Profile.Documents.PhotoWidth);
                photos.Add((await StoreAsync(bytes, $"IMG_{day:yyyyMMdd}_{p + 1:0000}.jpg", "image/jpeg", photoOwner)).Id);
            }

            db.PhotoImportSessions.Add(new PhotoImportSession
            {
                UserId = photoOwner,
                FileIds = ImportJson.Serialize(photos),
                Options = ImportJson.Serialize(new PhotoImportOptions()),
                Decisions = ImportJson.Serialize(new Dictionary<string, PhotoDecision>()),
            });
        }

        // A phone's archive of a recorded trip, waiting to be read into a trip report.
        var archiveCave = open.Count > 0 ? rng.Pick(open) : null;
        if (archiveCave is not null && session.DevicePeople.Count > 0)
        {
            var (deviceUser, accountOf) = session.DevicePeople[0];
            var places = Enumerable.Range(0, 4).Select(i => new TestDataPhonePlace(
                Guid.CreateVersion7(), i == 0 ? session.Phrases.PhoneEntrance : session.Pack.Format(session.Phrases.PhoneMarker, i), $"P{i + 1}", i == 0 ? 0 : -rng.Between(10.0, 120.0), i == 0)).ToList();
            var started = new DateTimeOffset(TestDataPlanner.LastDay.Year - 1, rng.Between(5, 9), rng.Between(1, 28), rng.Between(7, 10), 0, 0, TimeSpan.Zero);
            var scans = places.Select((p, i) => new TestDataPhoneScan(p.Id, started.AddMinutes(20 + (i * rng.Between(15, 40))), i == 1 ? session.Phrases.FixedRope : null)).ToList();
            var archive = TestDataSpeleolocArchive.Write(
                ScratchDirectory, deviceUser, Guid.CreateVersion7(), archiveCave.Name, archiveCave.IdentificationCode, places,
                Guid.CreateVersion7(), session.Pack.Format(session.Phrases.PhoneTrip, archiveCave.Name), started, scans[^1].At.AddMinutes(90), session.Phrases.PhoneLog, scans);
            var file = await StoreAsync(archive, $"speleo_loc_{started:yyyy-MM-dd_HH-mm-ss}.zip", "application/zip", accountOf);
            db.SpeleolocImportSessions.Add(new SpeleolocImportSession
            {
                StoredFileId = file.Id,
                UserId = accountOf,
                Options = ImportJson.Serialize(new SpeleolocImportOptions()),
                Decisions = ImportJson.Serialize(new Dictionary<string, SpeleolocPointDecision>()),
            });
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>
    /// A terrain build over the first massif, asked for as an administrator asks for one — only
    /// where the installation can make terrain and has none, so a run never displaces terrain
    /// somebody built; and, over a terrain already finished, the hillshade and slope layers people
    /// draw caves over.
    /// </summary>
    public static async Task WriteTerrainAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        var finished = await db.TerrainBuilds.AsNoTracking()
            .Where(b => b.Status == TerrainBuildStatus.Succeeded)
            .OrderByDescending(b => b.IsActive).ThenByDescending(b => b.FinishedAt)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);
        if (finished is { } buildId)
        {
            foreach (var derivative in new[] { TerrainDerivative.Hillshade, TerrainDerivative.Slope })
            {
                var settings = TerrainDerivativeRegistry.Normalise(new TerrainDerivativeSettings { Derivative = derivative });
                var hash = TerrainDerivativeRegistry.Fingerprint(settings);
                if (await db.TerrainDerivativeLayers.AnyAsync(l => l.TerrainBuildId == buildId && l.Derivative == derivative && l.SettingsHash == hash, ct))
                {
                    continue;
                }

                var layer = new TerrainDerivativeLayer
                {
                    TerrainBuildId = buildId,
                    Derivative = derivative,
                    Settings = TerrainDerivativeRegistry.Describe(settings),
                    SettingsHash = hash,
                    Name = derivative == TerrainDerivative.Hillshade ? session.Phrases.HillshadeLayer : session.Phrases.SlopeLayer,
                };
                db.TerrainDerivativeLayers.Add(layer);
                db.ProcessingJobs.Add(Job(ProcessingJobKinds.TerrainDerivative, new TerrainDerivativePayload(layer.Id)));
                await db.SaveChangesAsync(ct);
                session.Register(db, "terrain_derivative_layers", layer.Id);
                session.Count(TestDataSession.CountKind("terrain_derivative_layers"));
            }

            await db.SaveChangesAsync(ct);
        }
        else
        {
            session.Note(TestDataNotes.NoTerrainDerivatives);
        }

        var canBake = services.GetService<IOptions<TerrainBuildOptions>>()?.Value.BakeEnabled == true;
        if (!session.Profile.Geodata.TerrainBuild || !canBake || await db.TerrainBuilds.AnyAsync(ct))
        {
            session.Note(TestDataNotes.NoTerrainBuild);
            return;
        }

        var region = session.Plan.Regions[0].Region;
        var extent = new GeometryFactory(new PrecisionModel(), 4326).CreatePolygon(
        [
            new Coordinate(region.West, region.South), new Coordinate(region.East, region.South),
            new Coordinate(region.East, region.North), new Coordinate(region.West, region.North), new Coordinate(region.West, region.South),
        ]);
        var build = new TerrainBuild
        {
            Extent = extent,
            RequestedMaxDepth = 14,
            SourceResolutionM = CopernicusCoverage.SourceResolutionM,
            VerticalAccuracyM = CopernicusCoverage.VerticalAccuracyM,
            VerticalAccuracyStatistic = CopernicusCoverage.VerticalAccuracyStatistic,
            AccuracySource = CopernicusCoverage.AccuracySource,
        };
        db.TerrainBuilds.Add(build);
        db.TerrainBuildSources.Add(new TerrainBuildSource
        {
            TerrainBuildId = build.Id,
            Kind = TerrainBuildSourceKind.Fetched,
            Reference = CopernicusCoverage.Name,
            Attribution = CopernicusCoverage.Attribution,
            Licence = CopernicusCoverage.Licence,
        });
        db.ProcessingJobs.Add(Job(ProcessingJobKinds.TerrainBuild, new TerrainBuildPayload(build.Id)));
        await db.SaveChangesAsync(ct);
        session.Register(db, "terrain_builds", build.Id);
        session.Count(TestDataSession.CountKind("terrain_builds"));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A tile layer a club serves from its own machine, added by hand and switched off: it shows
    /// in the administrators' list of layers and never on anybody's map, since its address leads
    /// nowhere.
    /// </summary>
    public static async Task WriteMapLayerAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        var name = session.Pack.Format(session.Phrases.ClubMapLayer, session.Profile.Seed.ToString(CultureInfo.InvariantCulture));
        if (await db.MapLayers.AnyAsync(l => l.Name == name, ct))
        {
            return;
        }

        db.MapLayers.Add(new MapLayer
        {
            Name = name,
            LayerKind = MapLayerKind.Xyz,
            UrlTemplate = "https://tiles.club.invalid/{z}/{x}/{y}.png",
            Attribution = session.Phrases.GeneratorCredit,
            GroupName = session.Phrases.GeneratedLayerGroup,
            MinZoom = 8,
            MaxZoom = 17,
            Enabled = false,
            SortOrder = 9000,
        });
        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>The caves a file anybody might hold can name: open to everyone or every account, and not protected.</summary>
    internal static List<PlannedCave> OpenCaves(TestDataSession session) =>
        [.. session.Plan.Caves.Where(c => session.Caves.ContainsKey(c.Index) && !c.LocationProtected
            && c.Visibility is Visibility.Public or Visibility.Authenticated)];

    /// <summary>An account of the run to own a file, or the run's own account when it made none.</summary>
    internal static Guid AccountOwner(TestDataSession session, TestDataRng rng)
    {
        if (session.Users.Count == 0)
        {
            return session.OwnerUserId;
        }

        var accounts = session.Users.OrderBy(u => u.Key).Select(u => u.Value).ToList();
        return rng.Pick(accounts);
    }


    internal static ProcessingJob Job<T>(string kind, T payload) => new() { Kind = kind, Payload = Payload(payload) };

    private static string Payload<T>(T payload) => JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);

    private static string Massif(string regionCode) =>
        TestDataRegions.Find(regionCode)?.MassifName ?? regionCode;

    /// <summary>The account whose uploads are reviewed: one the people part marked so, or one of the run's members made so now.</summary>
    private static async Task<Guid?> ReviewedAccountAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        var ids = session.Users.Values.ToList();
        if (ids.Count == 0)
        {
            return null;
        }

        var marked = await db.Users.Where(u => ids.Contains(u.Id) && u.UploadsNeedReview && (u.LockoutEnd == null || u.LockoutEnd < DateTimeOffset.UtcNow)).OrderBy(u => u.Id).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (marked is not null)
        {
            return marked;
        }

        var member = await db.Users.Where(u => ids.Contains(u.Id) && (u.LockoutEnd == null || u.LockoutEnd < DateTimeOffset.UtcNow)).OrderBy(u => u.Id).FirstOrDefaultAsync(ct);
        if (member is null)
        {
            return null;
        }

        member.UploadsNeedReview = true;
        await db.SaveChangesAsync(ct);
        return member.Id;
    }

    /// <summary>
    /// A club's sheet of past trips, in the columns and the words clubs use. It stays Romanian in
    /// every language pack: it is the spreadsheet layout the trip-journal import reads.
    /// </summary>
    private static string TripSheet(TestDataSession session, TestDataRng rng)
    {
        var text = new StringBuilder("Nr crt,Data inceput,Data sfarsit,Titlu,Tara,Masiv/Zona,Pesteri,Propus de,Participanti,Detalii,Tip\n");
        var trips = session.Plan.Activity.Trips.Where(t => !t.Future && !t.Deleted && t.CaveIndices.Count > 0).Take(40).ToList();
        var row = 1;
        foreach (var trip in trips)
        {
            var cave = session.Plan.Caves[trip.CaveIndices[0]];
            var people = string.Join("; ", trip.Members.Take(6).Select(m => session.Plan.People.Cavers[m.CaverIndex].FullName));
            var proposer = trip.Members.Count > 0 ? session.Plan.People.Cavers[trip.Members[0].CaverIndex].FullName : string.Empty;
            text.Append(row++).Append(',')
                .Append(trip.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(',')
                .Append((trip.DateEnd ?? trip.Date).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(',')
                .Append(Csv(trip.Title)).Append(",Romania,")
                .Append(Csv(Massif(cave.RegionCode))).Append(',')
                .Append(Csv(cave.Name)).Append(',')
                .Append(Csv(proposer)).Append(',')
                .Append(Csv(people)).Append(',')
                .Append(Csv(rng.Chance(0.5) ? "fără incidente" : "apă mare la intrare")).Append(',')
                .Append(Csv(trip.TypeCode)).Append('\n');
        }

        return text.ToString();
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', ';']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
