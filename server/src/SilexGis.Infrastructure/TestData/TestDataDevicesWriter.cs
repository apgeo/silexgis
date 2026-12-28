// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Domain;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// Writes what the clubs' devices and survey tools left: the people the phones know and the
/// accounts they belong to, trips recorded on a phone, the sets of caves the phones keep, Therion
/// surveys and point clouds uploaded for processing (each with its public link to the results),
/// the processing profiles and rule sets people made for themselves, and an account's copy of its
/// own data asked for. Uploads are written as the upload routes write them and their processing
/// is queued, so the pipelines that run here — or report that they cannot — are the application's.
/// </summary>
public static class TestDataDevicesWriter
{
    /// <summary>The people the phones know: one per account that records trips, tied to the caver it is.</summary>
    public static async Task WriteDevicePeopleAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        var holders = session.Users.OrderBy(u => u.Key).Take(Math.Max(1, Math.Min(6, session.Profile.Geodata.Recordings))).ToList();
        foreach (var (caverIndex, account) in holders)
        {
            if (!session.Cavers.TryGetValue(caverIndex, out var caverId))
            {
                continue;
            }

            var rng = TestDataRng.For(session.Profile.Seed, "device-person", caverIndex);
            var caver = session.Plan.People.Cavers[caverIndex];
            var parts = caver.FullName.Split(' ', 2);
            var seen = new DateTimeOffset(TestDataPlanner.LastDay.Year - rng.Between(1, 3), rng.Between(1, 12), rng.Between(1, 28), 8, 0, 0, TimeSpan.Zero);
            var person = new DevicePerson
            {
                DeviceUserId = Guid.CreateVersion7(),
                Username = Tag.Slugify(caver.FullName).Replace("-", string.Empty, StringComparison.Ordinal),
                FirstName = parts[0],
                LastName = parts.Length > 1 ? parts[1] : null,
                CaverId = caverId,
                LinkSource = DevicePersonLinkSource.Device,
                FirstSeenAt = seen,
                LastSeenAt = seen.AddDays(rng.Between(10, 400)),
                UploadedByUserId = account,
            };
            db.DevicePersons.Add(person);
            session.DevicePeople.Add((person.DeviceUserId, account));
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>Trips recorded on a phone: the cave, when, and the places scanned on the way in and out.</summary>
    public static async Task WriteRecordingsAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        if (session.DevicePeople.Count == 0)
        {
            return;
        }

        var trips = session.Plan.Activity.Trips.Where(t => !t.Future && !t.Deleted && t.CaveIndices.Count > 0 && t.Entry is not null
            && session.Caves.ContainsKey(t.CaveIndices[0])).ToList();
        for (var n = 0; n < session.Profile.Geodata.Recordings && trips.Count > 0; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "recording", n);
            var trip = rng.Pick(trips);
            var (device, account) = session.DevicePeople[n % session.DevicePeople.Count];
            var cave = session.Plan.Caves[trip.CaveIndices[0]];
            var started = new DateTimeOffset(trip.Date.ToDateTime(trip.Entry!.Value), TimeSpan.Zero);
            var recording = new TripRecording
            {
                Id = Guid.CreateVersion7(),
                CaveFeatureId = session.Caves[cave.Index],
                Title = trip.Title,
                Description = session.Mark(session.Phrases.RecordingDescription),
                StartedAt = started,
                EndedAt = started.AddHours(rng.Between(2, 9)),
                OwnerUserId = account,
                CreatedByDeviceUserId = device,
                CavingGroupId = trip.ClubIndex is { } club && session.Clubs.TryGetValue(club, out var clubId) ? clubId : null,
                Visibility = trip.ClubIndex is not null ? Visibility.CavingGroup : Visibility.Private,
            };
            var at = started;
            for (var p = 0; p < rng.Between(2, 7); p++)
            {
                at = at.AddMinutes(rng.Between(10, 50));
                recording.Points.Add(new TripRecordingPoint
                {
                    Id = Guid.CreateVersion7(),
                    RecordingId = recording.Id,
                    ScannedAt = at,
                    Notes = p == 0 ? session.Phrases.RecordingEntranceNote : rng.Chance(0.3) ? session.Pack.ChamberName(rng) : null,
                });
            }

            db.TripRecordings.Add(recording);
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>The sets of caves a club keeps on its phones: a massif or two, bound to the club.</summary>
    public static async Task WriteSyncSetsAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        var clubs = session.Plan.People.Clubs.Where(c => session.Clubs.ContainsKey(c.Index)).ToList();
        for (var n = 0; n < session.Profile.Geodata.SyncSets && clubs.Count > 0 && session.Massifs.Count > 0; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "sync-set", n);
            var club = clubs[n % clubs.Count];
            var set = new SyncSet
            {
                Name = session.Pack.Format(session.Phrases.ClubPhones, club.Name),
                OwnerUserId = TestDataGeodataWriter.AccountOwner(session, rng),
                CavingGroupId = session.Clubs[club.Index],
                UploadVisibility = Visibility.CavingGroup,
            };
            db.SyncSets.Add(set);
            foreach (var massif in session.Massifs.Values.OrderBy(_ => rng.Next(1000)).Take(rng.Between(1, 2)))
            {
                db.SyncSetMembers.Add(new SyncSetMember { SyncSetId = set.Id, RootFeatureId = massif });
            }
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>
    /// TopoDroid surveys with their Therion source, uploaded for compiling, a few point clouds scanned in the larger caves, and
    /// what their uploaders set for themselves: which results they always want, a processing profile.
    /// </summary>
    public static async Task WriteSurveyUploadsAsync(SilexGisDbContext db, IServiceProvider services, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(session);
        var documents = services.GetRequiredService<DocumentWriteService>();
        var intake = services.GetRequiredService<ContentIntake>();
        var links = services.GetService<ISurveyUploadLinkIssuer>();
        var settings = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SurveyUploadOptions>>().Value;
        var surveyed = TestDataGeodataWriter.OpenCaves(session).Where(c => c.Network is not null).OrderByDescending(c => c.SurveyedLength ?? 0).ToList();
        if (surveyed.Count == 0)
        {
            return;
        }

        // A few uploaders always want an extra result, and one keeps links to their members only. The first survey's uploader
        // leads the list, so that a run with a single survey still makes a link: a scan has none.
        var firstUploader = TestDataGeodataWriter.AccountOwner(session, TestDataRng.For(session.Profile.Seed, "survey-upload", 0));
        foreach (var (account, i) in session.Users.OrderBy(u => u.Value != firstUploader).ThenBy(u => u.Key).Take(3).Select((u, i) => (u.Value, i)))
        {
            db.SurveyUploadPreferences.Add(new SurveyUploadPreference
            {
                UserId = account,
                AlwaysOutputs = i == 0 ? ["plan-pdf"] : [],
                PublicLinks = i != 2,
                DefaultLinkAudience = i == 1 ? SurveyUploadLinkAudience.Organization : SurveyUploadLinkAudience.Public,
            });
        }

        await session.SaveAndRegisterAsync(db, ct);

        for (var n = 0; n < session.Profile.Geodata.SurveyUploads; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "survey-upload", n);
            var cave = surveyed[n % surveyed.Count];
            var owner = TestDataGeodataWriter.AccountOwner(session, rng);
            var surveyName = TestDataTherion.Keyword(cave.Name);
            var team = session.Plan.People.Cavers.OrderBy(_ => rng.Next(1000)).Take(rng.Between(2, 4)).Select(c => c.FullName).ToList();
            var th = Encoding.UTF8.GetBytes(TestDataTherion.Th(cave.Network!, surveyName, cave.Name, team));
            var account = await db.SurveyUploadPreferences.AsNoTracking().Where(p => p.UserId == owner).Select(p => p.AlwaysOutputs).FirstOrDefaultAsync(ct) ?? [];
            var outputs = SurveyOutputs.Effective(null, settings.DefaultOutputList(), account, settings.AlwaysOutputList());
            var options = System.Text.Json.JsonSerializer.Serialize(
                new SurveyUploadRunOptions(true, outputs, SurveyUploadRunOptions.DefaultMapScale), System.Text.Json.JsonSerializerOptions.Web);
            var entrance = cave.Entrances[0];
            var archive = TestDataTopoDroid.Archive(cave.Network!, surveyName, cave.Name, team, entrance.Lon, entrance.Lat, entrance.AltitudeM, session.Phrases.InventedSurvey);
            await UploadAsync(db, documents, intake, links, session, cave, owner, SurveyOrigin.TopoDroid, session.Pack.Format(session.Phrases.SurveyTitle, cave.Name), surveyName,
                [(surveyName + ".zip", archive, SurveyUploadFileRole.Archive), (surveyName + ".th", th, SurveyUploadFileRole.TherionSource)], options, ct);
        }

        if (session.Profile.Geodata.PointClouds == 0)
        {
            return;
        }

        var schemas = services.GetRequiredService<ITypedPropertiesValidator>();
        var profiles = services.GetRequiredService<ProcessingProfileResolver>();
        for (var n = 0; n < session.Profile.Geodata.PointClouds; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "point-cloud", n);
            var cave = surveyed[n % surveyed.Count];
            var owner = TestDataGeodataWriter.AccountOwner(session, rng);
            var recipe = PointCloudRecipes.Default(schemas);

            // The uploader's own setting for one step, chosen for this upload and remembered for the next.
            var ctx = await Permissions.AccessContextResolver.ResolveAsync(db, owner, ct);
            var profile = await PersonalProfileAsync(db, session, owner, recipe, ct);
            IReadOnlyDictionary<string, Guid> chosen = new Dictionary<string, Guid>();
            if (profile is not null)
            {
                var (resolution, problem) = await profiles.ApplyAsync(ctx, recipe, [profile.Value], ct);
                if (problem is null && resolution is not null)
                {
                    recipe = resolution.Recipe;
                    chosen = resolution.Chosen;
                }
            }

            var las = TestDataLas.Write(TestDataLas.PassageCloud(rng, cave.Network!, 20_000));
            var scanName = $"scan-{Tag.Slugify(cave.Name)}-{n + 1}";
            await UploadAsync(db, documents, intake, links, session, cave, owner, SurveyOrigin.PointCloud, session.Pack.Format(session.Phrases.ScanTitle, cave.Name), scanName,
                [(scanName + ".las", las, SurveyUploadFileRole.Archive)], ScanRecipes.ToOptionsJson(recipe), ct);
            await profiles.RememberAsync(owner, chosen, ct);
        }
    }

    /// <summary>Rule sets people made from the shipped one, with a word of their own added.</summary>
    public static async Task WriteTermRuleSetsAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        foreach (var (account, i) in session.Users.Values.OrderBy(u => u).Take(2).Select((a, i) => (a, i)))
        {
            var name = session.Phrases.TermRuleSetNames[i == 0 ? 0 : 1];
            db.TermRuleSets.Add(new TermRuleSet
            {
                Name = name,
                Description = session.Phrases.TermRuleSetDescription,
                Scope = TermRuleScope.User,
                OwnerUserId = account,
                IsDefault = !await db.TermRuleSets.AnyAsync(s => s.Scope == TermRuleScope.User && s.OwnerUserId == account && s.IsDefault, ct),
                Rules = ImportJson.Serialize(new TermRuleDocument
                {
                    Name = name,
                    Description = session.Phrases.TermRuleDocumentDescription,
                    Rules = TermRuleSeeds.Default,
                }),
            });
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    /// <summary>A copy of an account's own data, asked for and queued as the account's page asks for it.</summary>
    public static async Task WriteAccountExportAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        var account = session.Users.Values.OrderBy(u => u).Cast<Guid?>().FirstOrDefault();
        if (account is null || await db.AccountDataExports.AnyAsync(
                e => e.UserId == account && (e.Status == AccountExportStatus.Queued || e.Status == AccountExportStatus.Running), ct))
        {
            return;
        }

        var export = new AccountDataExport { UserId = account.Value };
        db.AccountDataExports.Add(export);
        db.ProcessingJobs.Add(TestDataGeodataWriter.Job(ProcessingJobKinds.AccountDataExport, new AccountDataExportPayload(export.Id)));
        await session.SaveAndRegisterAsync(db, ct);
    }

    private static async Task UploadAsync(
        SilexGisDbContext db,
        DocumentWriteService documents,
        ContentIntake intake,
        ISurveyUploadLinkIssuer? links,
        TestDataSession session,
        PlannedCave cave,
        Guid owner,
        SurveyOrigin origin,
        string title,
        string surveyName,
        IReadOnlyList<(string Name, byte[] Bytes, SurveyUploadFileRole Role)> files,
        string options,
        CancellationToken ct)
    {
        var caveId = session.Caves[cave.Index];
        var key = CaveSurveyMatching.KeyOf(surveyName);
        var survey = await db.CaveSurveys.FirstOrDefaultAsync(s => s.CaveFeatureId == caveId && s.Source == origin && s.ExternalKey == key, ct);
        if (survey is null)
        {
            survey = new CaveSurvey { CaveFeatureId = caveId, Title = title, Source = origin, ExternalKey = key };
            db.CaveSurveys.Add(survey);
        }

        var latest = await db.SurveyUploads.AsNoTracking().Where(u => u.CaveSurveyId == survey.Id).MaxAsync(u => (DateTimeOffset?)u.VersionAt, ct);
        var now = DateTimeOffset.UtcNow;
        var batch = new UploadBatch
        {
            Source = UploadSource.SurveyUpload,
            Status = UploadBatchStatus.Completed,
            StartedByUserId = owner,
            Label = title.Length > 200 ? title[..200] : title,
            CompletedAt = now,
        };
        db.UploadBatches.Add(batch);
        var upload = new SurveyUpload
        {
            CaveFeatureId = caveId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = origin,
            ClientName = origin == SurveyOrigin.TopoDroid ? "TopoDroid" : "Scanner",
            SurveyTitle = title,
            SurveyName = key,
            VersionAt = SurveyVersionStamp.Next(now, latest),
            Options = options,
            RequestedBy = owner,
            ExpiresAt = now.AddHours(24),
            Status = SurveyUploadStatus.Queued,
        };
        db.SurveyUploads.Add(upload);
        foreach (var (name, bytes, role) in files)
        {
            await using var stream = new MemoryStream(bytes, writable: false);
            var content = await intake.FromStreamAsync(stream, name, "application/octet-stream", ct);
            var kind = SurveySourceFormats.ClaimedKind(name, origin);
            var file = new SurveyUploadFile
            {
                SurveyUploadId = upload.Id,
                Name = name,
                Role = role,
                DeclaredSize = content.SizeBytes,
                ReceivedSize = content.SizeBytes,
                Sha256 = content.Sha256,
                Status = SurveyUploadFileStatus.Stored,
            };
            DocumentFile stored;
            if (kind is { } sourceKind)
            {
                stored = documents.Create(content with { MimeType = SurveySourceFormats.MediaTypeFor(sourceKind), Kind = FileKind.Survey },
                    Path.GetFileNameWithoutExtension(name), owner, owner);
                var source = new SurveySource
                {
                    CaveFeatureId = caveId,
                    DocumentId = stored.Version.DocumentId,
                    Kind = sourceKind,
                    Name = name,
                    OriginalFileName = name,
                    CaveSurveyId = survey.Id,
                    SurveyUploadId = upload.Id,
                };
                db.SurveySources.Add(source);
                file.SurveySourceId = source.Id;
            }
            else
            {
                stored = documents.Create(content, Path.GetFileNameWithoutExtension(name), owner, owner);
                db.Attachments.Add(new Attachment { FileId = stored.File.Id, FeatureId = caveId, Role = AttachmentRole.Other, AddedBy = owner });
            }

            db.Documents.Local.First(d => d.Id == stored.Version.DocumentId).UploadBatchId = batch.Id;
            file.DocumentId = stored.Version.DocumentId;
            db.SurveyUploadFiles.Add(file);
        }

        db.ProcessingJobs.Add(TestDataGeodataWriter.Job(
            ScanOrigins.IsScan(origin) ? ProcessingJobKinds.PointCloudPipeline : ProcessingJobKinds.SurveyUploadPipeline,
            new SurveyUploadPipelinePayload(upload.Id)));

        // The link to the results, as the upload's completion makes it — unless it is a scan or the uploader keeps none.
        var wantsLink = await db.SurveyUploadPreferences.AsNoTracking().Where(p => p.UserId == owner).Select(p => (bool?)p.PublicLinks).FirstOrDefaultAsync(ct) ?? true;
        if (links is { InstallationOn: true } && wantsLink && SurveyUploadPublicLinks.HasPublicPage(origin))
        {
            links.Issue(upload, owner, cave.Visibility == Visibility.Public ? SurveyUploadLinkAudience.Public : SurveyUploadLinkAudience.Organization);
        }

        await session.SaveAndRegisterAsync(db, ct);
        session.Register(db, "upload_batches", batch.Id);
        session.Count(TestDataSession.CountKind("upload_batches"));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The uploader's own named setting for one step the recipe runs — the tiling, at the values it
    /// runs with now — saved as a personal profile; null when the recipe has no step with settings.
    /// </summary>
    private static async Task<Guid?> PersonalProfileAsync(SilexGisDbContext db, TestDataSession session, Guid owner, ScanRecipe recipe, CancellationToken ct)
    {
        var step = recipe.Steps.LastOrDefault(s => s.Parameters.ValueKind == System.Text.Json.JsonValueKind.Object && s.Parameters.EnumerateObject().Any());
        if (step is null)
        {
            return null;
        }

        var existing = await db.ProcessingProfiles.Where(p => p.OwnerUserId == owner && p.StepId == step.StepId && p.Scope == ProcessingProfileScope.Personal)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            return existing;
        }

        var profile = new ProcessingProfile
        {
            StepId = step.StepId,
            Name = session.Phrases.ScanProfileName,
            Description = session.Phrases.ScanProfileDescription,
            Scope = ProcessingProfileScope.Personal,
            OwnerUserId = owner,
            Values = step.Parameters.GetRawText(),
            Origin = ProcessingProfileOrigins.Edited,
        };
        db.ProcessingProfiles.Add(profile);
        await session.SaveAndRegisterAsync(db, ct);
        return profile.Id;
    }
}
