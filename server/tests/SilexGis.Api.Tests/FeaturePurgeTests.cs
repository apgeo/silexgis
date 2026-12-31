// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The pass that removes deleted caves, entrances and surface features for good where an
/// installation asks for that: what it takes, what it must leave, and what the list and the
/// restore say meanwhile.
/// </summary>
/// <remarks>
/// <para>
/// The removal itself takes a whole containment subtree whatever state its rows are in, so most of
/// what is here is about what keeps it from being asked: something standing or deleted since below
/// what is due, a restore in the same instant, and the rows other rules still read once they are
/// deleted.
/// </para>
/// <para>
/// Each test that expects something to be kept takes the reason away afterwards, where that can be
/// done, and runs the pass again: a row that stays for want of being due would pass the first half
/// alone. The clock is the test's, and a deletion is dated by moving its stamp.
/// </para>
/// </remarks>
public sealed class FeaturePurgeTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const int Days = 30;
    private static readonly TimeSpan Window = TimeSpan.FromDays(Days);

    private readonly SilexGisApiFactory factory;
    private readonly string connectionString;
    private readonly TestTimeProvider clock =
        new(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private Guid ownerId;
    private Guid readerId;
    private long sinkholeTypeId;

    public FeaturePurgeTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Features:DeletedRetentionDays"] = $"{Days}" },
            services =>
            {
                // A pass is run here by hand; a worker that claimed a queued one would be a second
                // runner over the same rows.
                JobWorkers.RemoveFrom(services);
                services.AddSingleton<TimeProvider>(clock);
            });
    }

    /// <summary>The moment at which something deleted then is exactly due.</summary>
    private DateTimeOffset Due => clock.Now - Window;

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"fpg-own-{suffix}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"fpg-rdr-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"fpg-own-{suffix}@t.local");
        sinkholeTypeId = await WithDbAsync(db => db.FeatureTypes.Where(t => t.Code == "sinkhole").Select(t => t.Id).SingleAsync());
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task The_pass_takes_a_cave_at_the_end_of_its_window_with_what_it_contained_and_leaves_the_library_alone()
    {
        var cave = await AddCaveAsync("taken");
        var inside = await AddPlaceAsync("inside", cave);
        var trip = await AddTripAsync(cave);
        var photo = await UploadPhotoAsync();
        await AttachAsync(photo, "feature", cave);
        var model = await WithDbAsync(async db =>
        {
            var row = new SurveyModel
            {
                CaveFeatureId = cave, Name = "Invented model", FileId = photo,
                Format = SurveyModelFormat.Lox, Status = SurveyModelStatus.Ready,
            };
            db.SurveyModels.Add(row);
            // Relates the model to the trip and nothing else, so it means nothing without either.
            var link = new ResLink { ShortCode = suffix, Description = "Invented" };
            db.ResLinks.Add(link);
            db.ResLinkMembers.AddRange(
                new ResLinkMember { ResLinkId = link.Id, EntityType = AttachedEntityType.SurveyModel, EntityId = row.Id },
                new ResLinkMember { ResLinkId = link.Id, EntityType = AttachedEntityType.TripLog, EntityId = trip });
            await db.SaveChangesAsync();
            return row.Id;
        });
        await DeleteAsync(cave, Due + TimeSpan.FromSeconds(1));

        await RunPurgeAsync();
        (await RemainingAsync(cave, inside)).ShouldBe(2, "a second short of the window nothing goes");

        clock.Now += TimeSpan.FromSeconds(1);
        await RunPurgeAsync();
        (await RemainingAsync(cave, inside)).ShouldBe(0);

        await WithDbAsync(async db =>
        {
            (await db.SurveyModels.IgnoreQueryFilters().CountAsync(m => m.Id == model)).ShouldBe(0);
            (await db.Attachments.CountAsync(a => a.FileId == photo)).ShouldBe(0);
            // Neither end of a relation is left pointing at nothing, nor the relation with one end.
            (await db.ResLinkMembers.CountAsync(m => m.EntityId == model || m.EntityId == trip)).ShouldBe(0);
            (await db.ResLinks.CountAsync(l => !db.ResLinkMembers.Any(m => m.ResLinkId == l.Id))).ShouldBe(0);

            (await db.TripLogs.CountAsync(t => t.Id == trip)).ShouldBe(1);
            var file = await db.StoredFiles.SingleAsync(f => f.Id == photo);
            using var scope = factory.Services.CreateScope();
            File.Exists(scope.ServiceProvider.GetRequiredService<IFileStore>().GetAbsolutePath(file.StoragePath)).ShouldBeTrue();
            return 0;
        });
    }

    /// <summary>
    /// No delete leaves something standing under something deleted, and the removal does not look:
    /// it takes what the container contains. So the pass has to.
    /// </summary>
    [Fact]
    public async Task Something_standing_inside_what_is_due_keeps_it()
    {
        var cave = await AddCaveAsync("container");
        var standing = await AddPlaceAsync("standing", cave);
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));
        await StampAsync(standing, null);

        await RunPurgeAsync();
        (await RemainingAsync(cave, standing)).ShouldBe(2);
        (await PurgeDirectlyAsync(cave)).ShouldBeFalse("the removal itself refuses it, not only the pass's choice");
        (await RemainingAsync(cave, standing)).ShouldBe(2);

        await StampAsync(standing, Due - TimeSpan.FromDays(1));
        await RunPurgeAsync();
        (await RemainingAsync(cave, standing)).ShouldBe(0);
    }

    [Fact]
    public async Task Something_inside_that_was_deleted_later_keeps_what_is_due_until_its_own_window_ends()
    {
        var cave = await AddCaveAsync("container");
        var later = await AddPlaceAsync("later", cave);
        await DeleteAsync(cave, Due - TimeSpan.FromDays(5));
        await StampAsync(later, Due + TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(cave, later)).ShouldBe(2);
        (await PurgeDirectlyAsync(cave)).ShouldBeFalse();

        clock.Now += TimeSpan.FromDays(1);
        await RunPurgeAsync();
        (await RemainingAsync(cave, later)).ShouldBe(0);
    }

    [Fact]
    public async Task What_was_deleted_before_its_container_goes_alone_and_the_container_can_still_be_put_back()
    {
        var cave = await AddCaveAsync("container");
        var earlier = await AddPlaceAsync("earlier", cave);
        var with = await AddPlaceAsync("with", cave);
        await DeleteAsync(earlier, Due - TimeSpan.FromDays(1));
        await DeleteAsync(cave, Due + TimeSpan.FromDays(2));

        await RunPurgeAsync();
        (await RemainingAsync(earlier)).ShouldBe(0);
        (await RemainingAsync(cave, with)).ShouldBe(2);

        (await RestoreAsync(owner, cave)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StandingAsync(cave, with)).ShouldBe(2);
    }

    /// <summary>
    /// Kept by a phone's map sheet, the cave keeps what went with it: taken ahead of the cave, a
    /// place would be missing from a restore that is still offered.
    /// </summary>
    [Fact]
    public async Task What_went_with_a_container_is_not_taken_ahead_of_it()
    {
        var cave = await AddCaveAsync("with a sheet");
        var inside = await AddPlaceAsync("inside", cave);
        var photo = await UploadPhotoAsync();
        var sheet = await WithDbAsync(async db =>
        {
            var map = new RasterMap
            {
                Id = Guid.NewGuid(), CaveFeatureId = cave, Title = "Invented sheet", OwnerUserId = ownerId,
                DocumentId = await db.StoredFiles.Where(f => f.Id == photo)
                    .Join(db.DocumentVersions, f => f.DocumentVersionId, v => v.Id, (f, v) => v.DocumentId).SingleAsync(),
                DeletedAt = clock.Now,
            };
            db.RasterMaps.Add(map);
            await db.SaveChangesAsync();
            return map.Id;
        });
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(cave, inside)).ShouldBe(2);
        (await DeletedAsync(owner))[cave].ShouldBeNull("nothing removes it, so it has no date");

        await WithDbAsync(db => db.RasterMaps.IgnoreQueryFilters().Where(m => m.Id == sheet).ExecuteDeleteAsync());
        await RunPurgeAsync();
        (await RemainingAsync(cave, inside)).ShouldBe(0);
    }

    /// <summary>
    /// What a phone recorded, a linked survey repository and an upload being processed each keep
    /// the cave they belong to, and each is ended by means of its own.
    /// </summary>
    [Theory]
    [InlineData("recording")]
    [InlineData("point")]
    [InlineData("repository")]
    [InlineData("upload")]
    public async Task What_another_record_still_needs_is_kept_until_that_record_is_gone(string holder)
    {
        var cave = await AddCaveAsync($"held by a {holder}");
        var elsewhere = await AddCaveAsync("not deleted");
        await WithDbAsync(async db =>
        {
            switch (holder)
            {
                case "recording":
                    db.TripRecordings.Add(Recording(cave));
                    break;
                case "point":
                    var recording = Recording(elsewhere);
                    recording.Points.Add(new TripRecordingPoint
                    {
                        Id = Guid.NewGuid(), PlaceFeatureId = cave, ScannedAt = clock.Now, DeletedAt = clock.Now,
                    });
                    db.TripRecordings.Add(recording);
                    break;
                case "repository":
                    db.PipelineProjects.Add(new PipelineProject
                    {
                        CaveFeatureId = cave, Name = $"Invented repository {suffix}", Branch = "main",
                        RepositoryUrl = $"https://example.invalid/{suffix}.git",
                        CreatedBy = ownerId, OwnerUserId = ownerId,
                    });
                    break;
                default:
                    var survey = new CaveSurvey { CaveFeatureId = cave, Title = $"Invented survey {suffix}" };
                    var batch = new UploadBatch { StartedByUserId = ownerId };
                    db.AddRange(survey, batch);
                    await db.SaveChangesAsync();
                    db.SurveyUploads.Add(new SurveyUpload
                    {
                        CaveFeatureId = cave, CaveSurveyId = survey.Id, UploadBatchId = batch.Id,
                        SurveyTitle = $"Invented upload {suffix}", RequestedBy = ownerId,
                        VersionAt = clock.Now, ExpiresAt = clock.Now.AddDays(1),
                        Status = SurveyUploadStatus.Running,
                    });
                    break;
            }

            return await db.SaveChangesAsync();
        });
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(cave)).ShouldBe(1);
        (await DeletedAsync(owner))[cave].ShouldBeNull("nothing removes it, so it has no date");

        await WithDbAsync(db => holder switch
        {
            "recording" => db.TripRecordings.IgnoreQueryFilters()
                .Where(r => r.CaveFeatureId == cave).ExecuteDeleteAsync(),
            "point" => db.TripRecordingPoints.IgnoreQueryFilters()
                .Where(p => p.PlaceFeatureId == cave).ExecuteDeleteAsync(),
            "repository" => db.PipelineProjects.IgnoreQueryFilters()
                .Where(p => p.CaveFeatureId == cave).ExecuteDeleteAsync(),
            _ => db.SurveyUploads.IgnoreQueryFilters().Where(u => u.CaveFeatureId == cave)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, SurveyUploadStatus.Succeeded)),
        });
        await RunPurgeAsync();
        (await RemainingAsync(cave)).ShouldBe(0);
    }

    [Fact]
    public async Task A_second_container_that_stands_is_left_when_the_first_goes()
    {
        var gone = await AddPlaceAsync("gone container");
        var stays = await AddPlaceAsync("standing container");
        var shared = await AddPlaceAsync("in both", gone, stays);
        var beside = await AddPlaceAsync("beside it", stays);
        await DeleteAsync(gone, Due - TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(gone, shared)).ShouldBe(0);
        (await StandingAsync(stays, beside)).ShouldBe(2);
    }

    /// <summary>
    /// The restore holds the row and commits while the pass waits for it. A pass that did not claim
    /// the row under the condition that made it due would remove what somebody was just told is back.
    /// </summary>
    [Fact]
    public async Task A_restore_in_the_same_instant_wins()
    {
        var cave = await AddCaveAsync("restored meanwhile");
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));

        await using var scope = factory.Services.CreateAsyncScope();
        var other = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using (var transaction = await other.Database.BeginTransactionAsync())
        {
            (await other.Database.ExecuteSqlAsync($"UPDATE features SET deleted_at = NULL WHERE id = {cave}")).ShouldBe(1);
            var pass = Task.Run(() => PurgeDirectlyAsync(cave));
            await LockWaits.UntilParkedAsync(other, 1, pass, "the pass", behindThisSession: true);
            await transaction.CommitAsync();
            (await pass).ShouldBeFalse();
        }

        (await StandingAsync(cave)).ShouldBe(1);
    }

    /// <summary>A restore that comes second finds nothing, writes no history of a restore, and says so.</summary>
    [Fact]
    public async Task A_restore_of_what_is_gone_is_not_found()
    {
        var cave = await AddCaveAsync("gone first");
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));
        await RunPurgeAsync();
        (await RemainingAsync(cave)).ShouldBe(0);

        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().RestoreAsync(cave)).ShouldBe(0);
        (await RestoreAsync(owner, cave)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A photograph on a trip into a protected cave is withheld from its position because the trip
    /// names the cave. The tie goes with the cave, so the cave does not go.
    /// </summary>
    [Fact]
    public async Task A_protected_cave_is_kept_and_a_photograph_tied_to_it_stays_without_its_position()
    {
        var cave = await AddCaveAsync("protected", locationProtected: true);
        var entrance = await AddPlaceAsync("inside a protected one", cave);
        var trip = await AddTripAsync(cave);
        var photo = await UploadPhotoAsync();
        await AttachAsync(photo, "tripLog", trip);
        (await PositionShownToReaderAsync(photo)).ShouldBeFalse("withheld before the deletion");

        await DeleteAsync(entrance, Due - TimeSpan.FromDays(2));
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));
        await RunPurgeAsync();

        (await RemainingAsync(cave, entrance)).ShouldBe(2);
        (await PositionShownToReaderAsync(photo)).ShouldBeFalse();
        (await DeletedAsync(owner))[cave].ShouldBeNull();
        (await RestoreAsync(owner, cave)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// An open cave joined to a protected one places it, so a photograph of the open one is
    /// withheld through the link, which would go with the open cave.
    /// </summary>
    [Fact]
    public async Task What_is_linked_to_a_protected_place_is_kept_while_the_link_is_there()
    {
        var guarded = await AddCaveAsync("protected neighbour", locationProtected: true);
        var from = await AddCaveAsync("links to it");
        var to = await AddCaveAsync("linked from it");
        await WithDbAsync(async db =>
        {
            var kind = await db.LinkKinds.Where(k => k.Locating).Select(k => k.Id).FirstAsync();
            db.FeatureLinks.AddRange(
                new FeatureLink { FromId = from, ToId = guarded, LinkKindId = kind },
                new FeatureLink { FromId = guarded, ToId = to, LinkKindId = kind });
            return await db.SaveChangesAsync();
        });
        await DeleteAsync(from, Due - TimeSpan.FromDays(1));
        await DeleteAsync(to, Due - TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(from, to)).ShouldBe(2);

        await WithDbAsync(db => db.FeatureLinks.Where(l => l.FromId == guarded || l.ToId == guarded).ExecuteDeleteAsync());
        await RunPurgeAsync();
        (await RemainingAsync(from, to)).ShouldBe(0);
    }

    /// <summary>A rule refusing a cave refuses the documents about it, and is asked of the cave.</summary>
    [Fact]
    public async Task A_cave_a_rule_refuses_to_somebody_is_kept_with_the_rule()
    {
        var cave = await AddCaveAsync("refused");
        var rule = await RuleAsync(cave, AccessEffect.Deny);
        await DeleteAsync(cave, Due - TimeSpan.FromDays(1));

        await RunPurgeAsync();
        (await RemainingAsync(cave)).ShouldBe(1);

        await WithDbAsync(db => db.AccessEntries.Where(e => e.Id == rule).ExecuteDeleteAsync());
        await RunPurgeAsync();
        (await RemainingAsync(cave)).ShouldBe(0);
    }

    /// <summary>
    /// One that will not go costs the others nothing, and nothing of its removal is left staged for
    /// the save the worker makes on its own context afterwards: what hangs on it is still there, and
    /// no history says that it went.
    /// </summary>
    [Fact]
    public async Task One_that_cannot_be_removed_does_not_stop_the_pass_or_leave_anything_staged()
    {
        var stuck = await AddCaveAsync("stuck");
        var rule = await RuleAsync(stuck, AccessEffect.Allow);
        var behind = await AddCaveAsync("behind");
        var neighbour = await AddCaveAsync("neighbour");
        await WithDbAsync(async db =>
        {
            db.FeatureLinks.Add(new FeatureLink
            {
                FromId = stuck, ToId = neighbour, LinkKindId = await db.LinkKinds.Select(k => k.Id).FirstAsync(),
            });
            return await db.SaveChangesAsync();
        });

        // What goes with a feature, the link here, is counted on the feature's own history.
        var key = stuck.ToString();
        Task<int> HistoryAsync() => WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == key));
        await DeleteAsync(stuck, Due - TimeSpan.FromDays(2));
        await DeleteAsync(behind, Due - TimeSpan.FromDays(1));
        var before = await HistoryAsync();
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION refuse_stuck_feature() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN
                IF OLD.name LIKE 'stuck %' THEN RAISE EXCEPTION 'this feature will not go'; END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER refuse_stuck_feature BEFORE DELETE ON features
                FOR EACH ROW EXECUTE FUNCTION refuse_stuck_feature();
            """));
        try
        {
            await RunPurgeAsync(saveAfterwards: true);
            (await RemainingAsync(stuck)).ShouldBe(1);
            (await RemainingAsync(behind)).ShouldBe(0);
            (await WithDbAsync(db => db.AccessEntries.CountAsync(e => e.Id == rule))).ShouldBe(1);
            (await HistoryAsync()).ShouldBe(before);
        }
        finally
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER refuse_stuck_feature ON features; DROP FUNCTION refuse_stuck_feature();"));
        }

        await RunPurgeAsync();
        (await RemainingAsync(stuck)).ShouldBe(0);
        (await HistoryAsync()).ShouldBeGreaterThan(before, "and it is recorded when it does go");
    }

    [Fact]
    public async Task The_list_says_when_each_goes_and_a_restore_is_refused_from_that_moment()
    {
        var cave = await AddCaveAsync("dated");
        var at = clock.Now - TimeSpan.FromDays(3);
        await DeleteAsync(cave, at);
        (await DeletedAsync(owner))[cave].ShouldBe(at + Window);
        (await JsonAsync(owner, "/api/v1/features/config")).GetProperty("deletedRetentionDays").GetInt32().ShouldBe(Days);
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/features/config")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // No pass has run: the date is what decides, not whether the removal got there.
        await StampAsync(cave, Due);
        (await DeletedAsync(owner)).ShouldNotContainKey(cave);
        var refused = await RestoreAsync(owner, cave);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .ShouldBe(FeatureDeletionRules.RestoreWindowPassedCode);

        await StampAsync(cave, Due + TimeSpan.FromSeconds(1));
        (await RestoreAsync(owner, cave)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_installation_that_sets_nothing_keeps_everything_and_schedules_nothing()
    {
        var cave = await AddCaveAsync("kept for ever");
        await DeleteAsync(cave, clock.Now - TimeSpan.FromDays(4000));
        using var keeping = new SilexGisApiFactory(connectionString, configureServices: JobWorkers.RemoveFrom);
        using var keeper = await AuthHelper.BearerClientAsync(keeping, $"fpg-own-{suffix}@t.local");

        (await JsonAsync(keeper, "/api/v1/features/config"))
            .GetProperty("deletedRetentionDays").ValueKind.ShouldBe(JsonValueKind.Null);
        (await DeletedAsync(keeper))[cave].ShouldBeNull();
        await RunPurgeAsync(keeping);
        (await RemainingAsync(cave)).ShouldBe(1);
        (await QueuedByATickAsync(new FeatureRetentionOptions())).ShouldBe(0);
        (await RestoreAsync(keeper, cave)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_tick_queues_one_pass_and_a_tick_beside_a_pending_one_queues_none()
    {
        var options = new FeatureRetentionOptions { DeletedRetentionDays = Days };
        (await QueuedByATickAsync(options)).ShouldBe(1);
        (await QueuedByATickAsync(options)).ShouldBe(0);
    }

    // ---- fixtures

    private async Task<int> QueuedByATickAsync(FeatureRetentionOptions options)
    {
        using var scheduler = new FeaturePurgeScheduler(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            NullLogger<FeaturePurgeScheduler>.Instance);
        var before = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.FeaturePurge)).Count;
        await scheduler.QueuePassAsync(CancellationToken.None);
        return (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.FeaturePurge)).Count - before;
    }

    /// <summary>The registered handler, run as the queue would, in a scope whose context the worker then saves on.</summary>
    private async Task RunPurgeAsync(SilexGisApiFactory? host = null, bool saveAfterwards = false)
    {
        await using var scope = (host ?? factory).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetServices<IProcessingJobHandler>()
            .Single(h => h.Kind == ProcessingJobKinds.FeaturePurge)
            .ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.FeaturePurge }, CancellationToken.None);
        if (saveAfterwards)
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SaveChangesAsync();
        }
    }

    /// <summary>The removal of one deletion, asked for without the pass's own choice of what is due.</summary>
    private async Task<bool> PurgeDirectlyAsync(Guid feature)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var removed = await scope.ServiceProvider.GetRequiredService<FeatureWriteService>()
            .PurgeDeletionAsync(feature, Due);
        if (removed)
        {
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        return removed;
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private Task<int> RemainingAsync(params Guid[] ids) =>
        WithDbAsync(db => db.Features.IgnoreQueryFilters().CountAsync(f => ids.Contains(f.Id)));

    private Task<int> StandingAsync(params Guid[] ids) =>
        WithDbAsync(db => db.Features.CountAsync(f => ids.Contains(f.Id)));

    private Task<int> StampAsync(Guid id, DateTimeOffset? at) => WithDbAsync(db => db.Features.IgnoreQueryFilters()
        .Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, at)));

    /// <summary>Deletes as the application does, then dates that one deletion.</summary>
    private async Task DeleteAsync(Guid feature, DateTimeOffset at)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var taken = await db.Features.Where(f => f.AncestorIds.Contains(feature)).Select(f => f.Id).ToListAsync();
        taken.ShouldContain(feature);
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().SoftDeleteAsync(feature);
        await db.SaveChangesAsync();
        (await db.Features.IgnoreQueryFilters().Where(f => taken.Contains(f.Id) && f.DeletedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, at))).ShouldBe(taken.Count);
    }

    private TripRecording Recording(Guid cave) => new()
    {
        Id = Guid.NewGuid(), CaveFeatureId = cave, Title = $"Invented recording {suffix}",
        StartedAt = clock.Now, OwnerUserId = ownerId,
    };

    private async Task<Guid> AddCaveAsync(string name, bool locationProtected = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var typeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        var feature = await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateCaveAsync(
            new Feature
            {
                Name = $"{name} {suffix}", OwnerUserId = ownerId, Visibility = Visibility.Authenticated,
                LocationProtected = locationProtected,
            },
            new Cave { CaveTypeId = typeId },
            []);
        await db.SaveChangesAsync();
        return feature.Id;
    }

    private async Task<Guid> AddPlaceAsync(string name, params Guid[] containers)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var place = await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateGenericAsync(
            new Feature
            {
                Name = $"{name} {suffix}", OwnerUserId = ownerId, Visibility = Visibility.Authenticated,
                FeatureTypeId = sinkholeTypeId, Geom = new Point(25.4, 45.4) { SRID = 4326 },
            },
            [.. containers.Select((id, index) => new ParentSpec(id, IsPrimary: index == 0))]);
        await db.SaveChangesAsync();
        return place.Id;
    }

    private async Task<long> RuleAsync(Guid feature, AccessEffect effect) => await WithDbAsync(async db =>
    {
        var entry = new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User, SubjectId = readerId, Effect = effect,
            Domain = AccessDomain.Features, Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object, ScopeFeatureId = feature,
        };
        db.AccessEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry.Id;
    });

    private async Task<Guid> AddTripAsync(Guid cave) => await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/trip-logs/", new
    {
        title = $"Invented trip {suffix} {Guid.NewGuid():N}"[..48],
        tripDate = "2026-07-20",
        caveIds = new[] { cave },
        participants = Array.Empty<object>(),
        visibility = "authenticated",
        hadIncident = false,
    }));

    private async Task<Guid> UploadPhotoAsync()
    {
        using var image = new MagickImage(MagickColors.SteelBlue, 48, 48) { Comment = $"{Guid.NewGuid()}" };
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(45), new Rational(30), new Rational(0)]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        exif.SetValue(ExifTag.GPSLongitude, [new Rational(25), new Rational(30), new Rational(0)]);
        image.SetProfile(exif);
        var bytes = new ByteArrayContent(image.ToByteArray(MagickFormat.Jpeg));
        bytes.Headers.ContentType = new("image/jpeg");
        using var form = new MultipartFormDataContent { { bytes, "file", "invented.jpg" } };
        return await CreatedIdAsync(await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form));
    }

    private async Task AttachAsync(Guid file, string entityType, Guid entity)
    {
        var attached = await owner.PostAsJsonAsync(
            "/api/v1/attachments/", new { fileId = file, entityType, entityId = entity, role = "photoInterior", sortOrder = 0 });
        attached.StatusCode.ShouldBe(HttpStatusCode.Created, await attached.Content.ReadAsStringAsync());
    }

    private async Task<bool> PositionShownToReaderAsync(Guid file)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<PhotoPositionDisclosure>()
            .DisclosableIdsAsync(new AccessContext(readerId, false, [], []), [file])).Contains(file);
    }

    private static async Task<Dictionary<Guid, DateTimeOffset?>> DeletedAsync(HttpClient client) =>
        (await JsonAsync(client, "/api/v1/features/deleted?pageSize=500")).GetProperty("items").EnumerateArray()
            .ToDictionary(
                i => i.GetProperty("id").GetGuid(),
                i => i.GetProperty("restorableUntil") is { ValueKind: not JsonValueKind.Null } until
                    ? until.GetDateTimeOffset()
                    : (DateTimeOffset?)null);

    private static Task<HttpResponseMessage> RestoreAsync(HttpClient client, Guid feature) =>
        client.PostAsync($"/api/v1/features/{feature}/restore", null);

    private static async Task<JsonElement> JsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }
}
