// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D;
using CaveSurvey = Therion.Cave3D.CaveSurvey;
using Therion.Cave3D.Parsing;

namespace SilexGis.Api.Tests;

/// <summary>
/// Asking for a stored survey to be read again: one model at a time, by somebody who may write the
/// cave's surveys, and every line plot of the installation at once, by an operator.
///
/// <para>
/// What is held here is that a second reading replaces the first and does not add to it, that it
/// puts back what a model was missing, that a model which could not be read gets another attempt,
/// that nobody queues a reading behind one already waiting, and that the action is closed to a
/// caller who may not write the cave or may not know where it is.
/// </para>
///
/// <para>
/// And that a model which has been read is never without its reading: it stays ready while
/// another reading waits or runs, and keeps what it had when that reading fails. Everything that
/// draws or measures a survey takes "not ready" to mean "holds nothing", so a finished model sent
/// back to waiting would lose its cave its figures and a running watch its drawing for as long as
/// the queue took.
/// </para>
/// </summary>
public sealed class SurveyModelReadingTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private long caveTypeId;

    public SurveyModelReadingTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            },
            // No background worker: every test here says when a queued reading runs, because what
            // is under test is the state a model is in between being asked for and being read.
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"srd-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"srd-read-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"srd-own-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"srd-read-{suffix}@t.local");
    }

    [Fact]
    public async Task Reading_a_model_again_queues_one_reading_and_leaves_one_set_of_rows_where_they_were()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);

        var first = await GetModelAsync(owner, modelId);
        first.GetProperty("status").GetString().ShouldBe("ready", first.ToString());
        var rowsAfterFirst = await CountRowsAsync(modelId);
        rowsAfterFirst.ShouldBe((Stations: 3, Shots: 2));
        var placedAfterFirst = await PlacesAsync(modelId);

        var asked = await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null);
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        var waiting = await asked.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("id").GetGuid().ShouldBe(modelId);

        // Still ready, and said to be on its way to being read again: the reading it holds is all
        // there, so nothing that uses the survey is told it has none.
        first.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        waiting.GetProperty("status").GetString().ShouldBe("ready");
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeTrue();
        (await StatusAsync(modelId)).ShouldBe(SurveyModelStatus.Ready);
        (await ListedAsync(caveId, modelId)).GetProperty("readingAgain").GetBoolean().ShouldBeTrue();

        // Exactly the job an upload queues, and one of it. The rows of the first reading are still
        // there while it waits: nothing is taken away before there is something to put in its place.
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);
        (await CountRowsAsync(modelId)).ShouldBe(rowsAfterFirst);

        await RunQueuedReadingAsync(modelId);

        var second = await GetModelAsync(owner, modelId);
        second.GetProperty("status").GetString().ShouldBe("ready", second.ToString());
        second.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        (await CountRowsAsync(modelId)).ShouldBe(rowsAfterFirst);

        // And where they were. A reading writes back the anchor it placed the file by and the next
        // reading is handed that anchor, so this would drift if the two were not the same point.
        second.GetProperty("anchorLongitude").GetDouble()
            .ShouldBe(first.GetProperty("anchorLongitude").GetDouble(), 1e-9);
        second.GetProperty("anchorLatitude").GetDouble()
            .ShouldBe(first.GetProperty("anchorLatitude").GetDouble(), 1e-9);
        var placedAfterSecond = await PlacesAsync(modelId);
        placedAfterSecond.Keys.ShouldBe(placedAfterFirst.Keys, ignoreOrder: true);
        foreach (var (name, place) in placedAfterFirst)
        {
            placedAfterSecond[name].Longitude.ShouldBe(place.Longitude, 1e-9);
            placedAfterSecond[name].Latitude.ShouldBe(place.Latitude, 1e-9);
            placedAfterSecond[name].AltitudeM.ShouldBe(place.AltitudeM, 1e-6);
        }

        // One centerline, rewritten, and still the cave's.
        (await CenterlinesOfAsync(caveId)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Two_models_of_one_cave_read_at_once_give_the_cave_one_default_centerline()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var firstId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        var secondId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        var first = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, firstId)).ShouldHaveSingleItem();
        var second = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, secondId)).ShouldHaveSingleItem();

        // Both readings reach the decision about the cave's first centerline while neither has
        // committed: each is parked on the cave's lock until both are there, then let go.
        await using (var stall = await RowStall.HoldCaveCenterlinesAsync(factory, caveId))
        {
            var reading = Task.WhenAll(
                Task.Run(() => QueuedJob.RunAsync(factory.Services, first.Id)),
                Task.Run(() => QueuedJob.RunAsync(factory.Services, second.Id)));
            await stall.WaitForWaitersAsync(2, reading);
            await stall.ReleaseAsync();
            await reading;
        }

        // Neither reading failed, the cave has a centerline from each and exactly one is its
        // shape, and the model that shape was read out of is the cave's current one.
        (await StatusAsync(firstId)).ShouldBe(SurveyModelStatus.Ready);
        (await StatusAsync(secondId)).ShouldBe(SurveyModelStatus.Ready);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var centerlines = await db.Centerlines.AsNoTracking().Where(c => c.CaveFeatureId == caveId).ToListAsync();
        centerlines.Count.ShouldBe(2);
        var shape = centerlines.Where(c => c.IsDefault).ShouldHaveSingleItem();
        (await db.SurveyModels.AsNoTracking().Where(m => m.CaveFeatureId == caveId && m.IsCurrent).Select(m => (Guid?)m.Id).ToListAsync())
            .ShouldBe([shape.SurveyModelId]);
    }

    /// <summary>
    /// The installation-wide hierarchy lock is held by the reading that creates a cave's
    /// centerline, and by no other. The first reading waits for it, because the new centerline's
    /// protection is derived from the cave's; a reading again only rewrites that centerline, and
    /// if it took the lock every feature creation and protection change anywhere would queue
    /// behind the whole delete and insert of a large survey.
    /// </summary>
    [Fact]
    public async Task Only_the_reading_that_creates_the_centerline_waits_for_the_hierarchy_lock()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());

        var first = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId)).ShouldHaveSingleItem();
        await using (var holder = factory.Services.CreateAsyncScope())
        {
            var db = holder.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await HierarchyLockSql.TakeAsync(db, TestContext.Current.CancellationToken);
            var reading = Task.Run(() => QueuedJob.RunAsync(factory.Services, first.Id), TestContext.Current.CancellationToken);
            await LockWaits.UntilParkedAsync(db, 1, reading, "the first reading of the model");
            await tx.CommitAsync(TestContext.Current.CancellationToken);
            await reading;
        }

        (await StatusAsync(modelId)).ShouldBe(SurveyModelStatus.Ready);
        (await CenterlinesOfAsync(caveId)).ShouldHaveSingleItem();

        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId)).ShouldHaveSingleItem();
        var parked = false;
        await using (var holder = factory.Services.CreateAsyncScope())
        {
            var db = holder.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await HierarchyLockSql.TakeAsync(db, TestContext.Current.CancellationToken);
            var reading = Task.Run(() => QueuedJob.RunAsync(factory.Services, again.Id), TestContext.Current.CancellationToken);

            // Done while the lock is still held, or seen waiting for it; the lock is let go either
            // way, so a reading that does wait finishes and the test fails on what it saw.
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!reading.IsCompleted && DateTime.UtcNow < deadline)
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()", TestContext.Current.CancellationToken);
                var waiting = await db.Database.SqlQueryRaw<long>(
                    "SELECT count(*) AS \"Value\" FROM pg_stat_activity "
                    + "WHERE datname = current_database() AND wait_event_type = 'Lock' "
                    + "AND pid <> pg_backend_pid()").SingleAsync(TestContext.Current.CancellationToken);
                if (waiting > 0)
                {
                    parked = true;
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            var doneWhileHeld = reading.IsCompleted;
            await tx.CommitAsync(TestContext.Current.CancellationToken);
            await reading;
            parked.ShouldBeFalse("reading a model again must not wait for the hierarchy lock");
            doneWhileHeld.ShouldBeTrue("reading a model again must finish while the hierarchy lock is held elsewhere");
        }

        (await StatusAsync(modelId)).ShouldBe(SurveyModelStatus.Ready);
        (await CenterlinesOfAsync(caveId)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Reading_a_model_again_puts_back_the_root_surveys_name_it_lacked()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);
        (await RootSurveyNameAsync(modelId)).ShouldBe("cave");

        // The state of a model read before the reader recorded the name: everything else in
        // place, this one column empty. Written directly, because no path through the application
        // takes it away.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.SurveyModels.Where(m => m.Id == modelId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.RootSurveyName, (string?)null));
        }

        (await RootSurveyNameAsync(modelId)).ShouldBeNull();

        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        await RunQueuedReadingAsync(modelId);

        (await RootSurveyNameAsync(modelId)).ShouldBe("cave");
    }

    /// <summary>
    /// A write to the cave's surveys, gated like one: refused to somebody who may only read the
    /// cave, and not acknowledged at all where the cave's position is closed to the caller.
    /// </summary>
    [Fact]
    public async Task Reading_a_model_again_is_gated_like_every_other_write_to_a_survey_model()
    {
        var open = await CreateCaveAsync(locationProtected: false);
        var visible = await UploadLocalLoxAsync(open, NamedRootCave());
        await RunQueuedReadingAsync(visible);

        var closed = await CreateCaveAsync(locationProtected: true);
        var withheld = await UploadLocalLoxAsync(closed, NamedRootCave());
        await RunQueuedReadingAsync(withheld);

        using var anonymous = factory.CreateClient();
        (await anonymous.PostAsync($"/api/v1/survey-models/{visible}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);

        // The reader can see the open cave's model — the list answers it — and still may not ask.
        (await reader.GetAsync($"/api/v1/survey-models/{visible}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.PostAsync($"/api/v1/survey-models/{visible}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);

        // On the protected cave the same reader is told there is no such model, in the words used
        // for a model that never existed, and the answer carries nothing read out of the survey.
        var refused = await reader.PostAsync($"/api/v1/survey-models/{withheld}/reading", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var refusal = await refused.Content.ReadAsStringAsync();
        var never = await reader.PostAsync($"/api/v1/survey-models/{Guid.NewGuid()}/reading", null);
        never.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        JsonDocument.Parse(refusal).RootElement.GetProperty("code").GetString()
            .ShouldBe("survey_model.not_found");
        JsonDocument.Parse(await never.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()
            .ShouldBe("survey_model.not_found");
        foreach (var name in (await PlacesAsync(withheld)).Keys)
        {
            refusal.ShouldNotContain(name);
        }

        // Neither refusal queued anything, and neither model was touched.
        (await QueuedReadingsAsync(visible)).ShouldBe(0);
        (await QueuedReadingsAsync(withheld)).ShouldBe(0);
        (await GetModelAsync(owner, visible)).GetProperty("status").GetString().ShouldBe("ready");
        (await GetModelAsync(owner, withheld)).GetProperty("status").GetString().ShouldBe("ready");

        // The same two requests from somebody who may write the caves and place them go through,
        // so what stopped the reader was who was asking and not the state the models were in.
        (await owner.PostAsync($"/api/v1/survey-models/{visible}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        (await owner.PostAsync($"/api/v1/survey-models/{withheld}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        (await QueuedReadingsAsync(visible)).ShouldBe(1);
        (await QueuedReadingsAsync(withheld)).ShouldBe(1);
    }

    [Fact]
    public async Task A_reading_is_not_queued_behind_one_that_is_waiting_or_running()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());

        // Just uploaded: its first reading is still in the queue.
        await ShouldBeRefusedAsInProgressAsync(modelId);
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);

        // Picked up by the worker and not yet finished.
        await SetStatusAsync(modelId, SurveyModelStatus.Processing);
        await ShouldBeRefusedAsInProgressAsync(modelId);
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);

        await SetStatusAsync(modelId, SurveyModelStatus.Pending);
        await RunQueuedReadingAsync(modelId);

        // Finished: now it may be asked for, once. The model says it is ready throughout, so what
        // refuses the second request is the reading that is queued, not the model's status.
        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        (await StatusAsync(modelId)).ShouldBe(SurveyModelStatus.Ready);
        await ShouldBeRefusedAsInProgressAsync(modelId);
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);

        // Picked up by the worker and not yet finished: still refused, and still one job.
        var running = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId)).Single().Id;
        await SetJobStatusAsync(running, ProcessingJobStatus.Running);
        await ShouldBeRefusedAsInProgressAsync(modelId);
        (await GetModelAsync(owner, modelId)).GetProperty("readingAgain").GetBoolean().ShouldBeTrue();

        // Over, however it ended: it may be asked for again.
        await SetJobStatusAsync(running, ProcessingJobStatus.Succeeded);
        (await GetModelAsync(owner, modelId)).GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);
    }

    /// <summary>
    /// Two requests arriving together for a model that is ready both find it ready, and there is
    /// no status for one of them to take from the other. Exactly one may queue a reading.
    /// </summary>
    [Fact]
    public async Task Two_requests_arriving_together_queue_one_reading()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(
            _ => owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)));

        answers.Count(a => a.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).ShouldBe(5);
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);
    }

    /// <summary>
    /// A model that has been read keeps its reading when another one fails. The transaction that
    /// would have replaced the rows never commits, so they are all still there, and a model marked
    /// as failed would be reported as holding nothing by every screen that uses it.
    /// </summary>
    [Fact]
    public async Task A_model_keeps_the_reading_it_had_when_another_reading_of_it_fails()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);
        var rows = await CountRowsAsync(modelId);
        rows.ShouldBe((Stations: 3, Shots: 2));
        var placed = await PlacesAsync(modelId);

        // The file can no longer be placed: a survey in plain metres whose zero point has no
        // position. Taken off the row directly, standing in for any reason a later reading fails
        // where an earlier one succeeded.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.SurveyModels.Where(m => m.Id == modelId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.Anchor, (Point?)null)
                    .SetProperty(m => m.AnchorHeightM, (double?)null));
        }

        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        var job = (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId)).Single().Id;
        await RunQueuedReadingAsync(modelId, expectFailure: true);

        // The failure is the job's, with its reason, and reaches whoever asked from there.
        var failedJob = await JobAsync(job);
        failedJob.Status.ShouldBe(ProcessingJobStatus.Failed);
        failedJob.Error.ShouldNotBeNullOrWhiteSpace();

        // The model is as it was: ready, uncomplaining, and holding every row in the same place.
        var after = await GetModelAsync(owner, modelId);
        after.GetProperty("status").GetString().ShouldBe("ready", after.ToString());
        after.GetProperty("processingError").ValueKind.ShouldBe(JsonValueKind.Null);
        after.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        (await CountRowsAsync(modelId)).ShouldBe(rows);
        (await PlacesAsync(modelId)).Keys.ShouldBe(placed.Keys, ignoreOrder: true);
        (await CenterlinesOfAsync(caveId)).ShouldHaveSingleItem();

        // And it may be asked for again, which a model stuck as being read never could be.
        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// A wall mesh may be asked for again like any other model, and its second conversion takes
    /// the place of the first. An upload may have one file derived from it and no more, so a
    /// conversion that only added its result would be refused at the save.
    /// </summary>
    [Fact]
    public async Task Converting_a_wall_mesh_again_replaces_the_mesh_it_had()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalStlAsync(caveId);
        await RunQueuedAsync(ProcessingJobKinds.SurveyMesh, modelId);

        var first = await GetModelAsync(owner, modelId);
        first.GetProperty("status").GetString().ShouldBe("ready", first.ToString());
        var uploadId = first.GetProperty("fileId").GetGuid();
        var firstMesh = (await DerivedFromAsync(uploadId)).ShouldHaveSingleItem();
        File.Exists(firstMesh.AbsolutePath).ShouldBeTrue();

        var asked = await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null);
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        var waiting = await asked.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("status").GetString().ShouldBe("ready");
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeTrue();
        waiting.GetProperty("meshUrl").GetString().ShouldNotBeNullOrWhiteSpace();
        await ShouldBeRefusedAsInProgressAsync(modelId);

        var job = (await QueuedForAsync(ProcessingJobKinds.SurveyMesh, modelId)).Single().Id;
        await RunQueuedAsync(ProcessingJobKinds.SurveyMesh, modelId);
        (await JobAsync(job)).Status.ShouldBe(ProcessingJobStatus.Succeeded);

        var second = await GetModelAsync(owner, modelId);
        second.GetProperty("status").GetString().ShouldBe("ready", second.ToString());
        second.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        second.GetProperty("triangleCount").GetInt32().ShouldBe(first.GetProperty("triangleCount").GetInt32());

        // One derived file, the new one, named by the model; the earlier one gone, row and bytes.
        var secondMesh = (await DerivedFromAsync(uploadId)).ShouldHaveSingleItem();
        secondMesh.Id.ShouldNotBe(firstMesh.Id);
        (await ConvertedFileIdAsync(modelId)).ShouldBe(secondMesh.Id);
        File.Exists(secondMesh.AbsolutePath).ShouldBeTrue();
        File.Exists(firstMesh.AbsolutePath).ShouldBeFalse();
    }

    /// <summary>
    /// A second conversion that fails leaves the model drawing the mesh it had, and leaves both
    /// the model and the job with an outcome: neither is left saying work is under way.
    /// </summary>
    [Fact]
    public async Task A_wall_mesh_keeps_the_mesh_it_had_when_converting_it_again_fails()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalStlAsync(caveId);
        await RunQueuedAsync(ProcessingJobKinds.SurveyMesh, modelId);

        var first = await GetModelAsync(owner, modelId);
        var uploadId = first.GetProperty("fileId").GetGuid();
        var mesh = (await DerivedFromAsync(uploadId)).ShouldHaveSingleItem();

        // The stored upload is no longer a mesh anybody can read.
        await File.WriteAllBytesAsync(await AbsolutePathOfAsync(uploadId), [1, 2, 3, 4, 5]);

        (await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null)).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        var job = (await QueuedForAsync(ProcessingJobKinds.SurveyMesh, modelId)).Single().Id;
        await RunQueuedAsync(ProcessingJobKinds.SurveyMesh, modelId, expectFailure: true);

        (await JobAsync(job)).Status.ShouldBe(ProcessingJobStatus.Failed);

        var after = await GetModelAsync(owner, modelId);
        after.GetProperty("status").GetString().ShouldBe("ready", after.ToString());
        after.GetProperty("processingError").ValueKind.ShouldBe(JsonValueKind.Null);
        after.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        (await ConvertedFileIdAsync(modelId)).ShouldBe(mesh.Id);
        (await DerivedFromAsync(uploadId)).ShouldHaveSingleItem().Id.ShouldBe(mesh.Id);
        File.Exists(mesh.AbsolutePath).ShouldBeTrue();
    }

    /// <summary>
    /// A wall mesh whose first conversion failed is marked as failed and can be asked for again:
    /// the outcome of a failed conversion is recorded, and is not the end of the model.
    /// </summary>
    [Fact]
    public async Task A_wall_mesh_that_could_not_be_converted_says_so_and_may_be_asked_for_again()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadAsync(caveId, "Walls.stl", [0, 1, 2, 3], DeclareOrigin);
        var job = (await QueuedForAsync(ProcessingJobKinds.SurveyMesh, modelId)).Single().Id;
        await RunQueuedAsync(ProcessingJobKinds.SurveyMesh, modelId, expectFailure: true);

        (await JobAsync(job)).Status.ShouldBe(ProcessingJobStatus.Failed);
        var failed = await GetModelAsync(owner, modelId);
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("processingError").GetString().ShouldNotBeNullOrWhiteSpace();

        var asked = await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null);
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        var waiting = await asked.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("status").GetString().ShouldBe("pending");
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        (await QueuedOfKindAsync(ProcessingJobKinds.SurveyMesh, modelId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_model_that_could_not_be_read_is_read_once_the_reason_is_gone()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);

        // A survey in plain metres with no position given for its zero point: it cannot be placed.
        var modelId = await UploadAsync(caveId, "Unplaced.lox", NamedRootCave());
        await RunQueuedReadingAsync(modelId, expectFailure: true);

        var failed = await GetModelAsync(owner, modelId);
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("processingError").GetString().ShouldNotBeNullOrWhiteSpace();
        (await CountRowsAsync(modelId)).ShouldBe((Stations: 0, Shots: 0));

        // The reason goes away. Given to the row directly: the reading takes the position off the
        // row, and what is under test is that a failed model gets another reading at all.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var model = await db.SurveyModels.SingleAsync(m => m.Id == modelId);
            model.Anchor = new Point(25.2, 45.5) { SRID = 4326 };
            model.AnchorHeightM = 1200;
            await db.SaveChangesAsync();
        }

        var asked = await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null);
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        var waiting = await asked.Content.ReadFromJsonAsync<JsonElement>();

        // Waiting, and no longer carrying the complaint of a reading that is about to be replaced.
        // It holds nothing, so waiting is what is true of it — unlike a model that has been read.
        waiting.GetProperty("status").GetString().ShouldBe("pending");
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeFalse();
        waiting.GetProperty("processingError").ValueKind.ShouldBe(JsonValueKind.Null);

        await RunQueuedReadingAsync(modelId);

        var read = await GetModelAsync(owner, modelId);
        read.GetProperty("status").GetString().ShouldBe("ready", read.ToString());
        read.GetProperty("processingError").ValueKind.ShouldBe(JsonValueKind.Null);
        (await CountRowsAsync(modelId)).ShouldBe((Stations: 3, Shots: 2));
    }

    [Fact]
    public async Task A_grid_survey_declared_local_offers_its_grid_and_is_placed_once_that_is_chosen()
    {
        // The middle of a survey written on UTM zone 35N, and its cave standing right there.
        const double easting = 360_000;
        const double northing = 5_042_000;
        var cave = new SilexGis.Infrastructure.Geodata.ProjCoordinateProjector().ToWgs84(32635, easting, northing).ShouldNotBeNull();
        var caveId = await CreateCaveAsync(locationProtected: false);
        await PlaceCaveAsync(caveId, cave.Longitude, cave.Latitude);

        // Declared as metres from a point, which is the mistake: refused, with the grid that fits.
        var modelId = await UploadAsync(caveId, "Grid.lox", NamedRootCave(easting, northing), DeclareOrigin);
        await RunQueuedReadingAsync(modelId, expectFailure: true);

        var failed = await GetModelAsync(owner, modelId);
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("suggestedSourceEpsg").GetInt32().ShouldBe(32635);
        failed.GetProperty("suggestsLocalMetres").GetBoolean().ShouldBeFalse();
        failed.GetProperty("suggestedOffByKm").GetDouble().ShouldBeLessThan(1);

        // Chosen, without uploading the file again.
        var changed = await owner.PutAsJsonAsync(
            $"/api/v1/survey-models/{modelId}/placement", new { sourceEpsg = 32635, originHeightM = 1500 });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        var waiting = await changed.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("status").GetString().ShouldBe("pending");
        waiting.GetProperty("sourceEpsg").GetInt32().ShouldBe(32635);
        waiting.GetProperty("suggestedSourceEpsg").ValueKind.ShouldBe(JsonValueKind.Null);

        // Asked twice while that reading waits, it is refused as any second reading is.
        var again = await owner.PutAsJsonAsync(
            $"/api/v1/survey-models/{modelId}/placement", new { sourceEpsg = 32634, originHeightM = 1500 });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict, await again.Content.ReadAsStringAsync());

        await RunQueuedReadingAsync(modelId);

        var read = await GetModelAsync(owner, modelId);
        read.GetProperty("status").GetString().ShouldBe("ready", read.ToString());
        read.GetProperty("sourceEpsg").GetInt32().ShouldBe(32635);
        read.GetProperty("anchorHeightM").GetDouble().ShouldBe(1500);
        read.GetProperty("suggestedSourceEpsg").ValueKind.ShouldBe(JsonValueKind.Null);
        read.GetProperty("placementOffByKm").ValueKind.ShouldBe(JsonValueKind.Null);
        SilexGis.Infrastructure.Surveys.SurveyPlacementCheck.DistanceKm(
                (read.GetProperty("anchorLongitude").GetDouble(), read.GetProperty("anchorLatitude").GetDouble()),
                (cave.Longitude, cave.Latitude))
            .ShouldBeLessThan(0.1);
    }

    [Fact]
    public async Task A_survey_read_in_the_wrong_zone_is_placed_and_offers_the_right_one()
    {
        // Written on zone 34N, declared as zone 35N: nothing refuses it, and it lands far away.
        const double easting = 650_000;
        const double northing = 4_990_000;
        var cave = new SilexGis.Infrastructure.Geodata.ProjCoordinateProjector().ToWgs84(32634, easting, northing).ShouldNotBeNull();
        var caveId = await CreateCaveAsync(locationProtected: false);
        await PlaceCaveAsync(caveId, cave.Longitude, cave.Latitude);

        var modelId = await UploadAsync(caveId, "Zone.lox", NamedRootCave(easting, northing), form =>
        {
            form.Add(new StringContent("32635"), "sourceEpsg");
            form.Add(new StringContent("800"), "originHeightM");
        });
        await RunQueuedReadingAsync(modelId);

        var read = await GetModelAsync(owner, modelId);
        read.GetProperty("status").GetString().ShouldBe("ready", read.ToString());
        read.GetProperty("placementOffByKm").GetDouble().ShouldBeGreaterThan(300);
        read.GetProperty("suggestedSourceEpsg").GetInt32().ShouldBe(32634);
    }

    [Fact]
    public async Task What_a_phone_is_told_of_a_grid_surveys_file_puts_every_station_where_it_is_stored()
    {
        // Far enough from the zone's middle that the grid is turned by over a degree and its metre
        // is not a metre on the ground, so that leaving either out would be seen.
        const double easting = 360_000;
        const double northing = 5_042_000;
        var caveId = await CreateCaveAsync(locationProtected: false);
        var file = NamedRootCave(easting, northing);
        var modelId = await UploadAsync(caveId, "Grid.lox", file, form =>
        {
            form.Add(new StringContent("32635"), "sourceEpsg");
            form.Add(new StringContent("800"), "originHeightM");
        });
        var set = await CreateSyncSetAsync(caveId);
        (await SyncedAsync(set, modelId)).TryGetProperty("placement", out _).ShouldBeFalse();

        await RunQueuedReadingAsync(modelId);

        var placement = (await SyncedAsync(set, modelId)).GetProperty("placement");
        placement.GetProperty("originX").GetDouble().ShouldBe(easting + 10);
        placement.GetProperty("originZ").GetDouble().ShouldBe(0);
        Math.Abs(placement.GetProperty("turnDeg").GetDouble()).ShouldBeGreaterThan(1);
        Math.Abs(placement.GetProperty("horizontalScale").GetDouble() - 1).ShouldBeGreaterThan(1e-5);

        await ShouldPlaceEveryStationAsync(placement, modelId, new()
        {
            ["cave.0"] = (easting, northing, 0),
            ["cave.entrance.1"] = (easting + 10, northing, -5),
            ["cave.entrance.2"] = (easting + 20, northing, -9),
        });
    }

    [Fact]
    public async Task A_local_surveys_placement_is_told_without_an_altitude_until_it_has_one_and_not_while_it_is_changed()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadAsync(caveId, "Local.lox", NamedRootCave(), form =>
        {
            form.Add(new StringContent("25.2"), "originLongitude");
            form.Add(new StringContent("45.5"), "originLatitude");
        });
        await RunQueuedReadingAsync(modelId);
        var set = await CreateSyncSetAsync(caveId);

        // No height was given: the stand-in zero is not passed off as an altitude.
        var relative = await SyncedAsync(set, modelId);
        var placement = relative.GetProperty("placement");
        placement.TryGetProperty("altitudeM", out _).ShouldBeFalse(placement.ToString());
        placement.GetProperty("originX").GetDouble().ShouldBe(0);
        placement.GetProperty("originY").GetDouble().ShouldBe(0);
        placement.GetProperty("horizontalScale").GetDouble().ShouldBe(1);
        placement.GetProperty("turnDeg").GetRawText().ShouldBe("0");
        placement.GetProperty("longitude").GetDouble().ShouldBe(25.2);

        // Declared anew, the row holds the new anchor and the file is not yet read under it.
        (await owner.PutAsJsonAsync($"/api/v1/survey-models/{modelId}/placement",
            new { originLongitude = 25.3, originLatitude = 45.6, originHeightM = 900 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var waiting = await SyncedAsync(set, modelId);
        waiting.TryGetProperty("placement", out _).ShouldBeFalse(waiting.ToString());
        Revision(waiting).ShouldBeGreaterThan(Revision(relative));

        await RunQueuedReadingAsync(modelId);
        var read = await SyncedAsync(set, modelId);
        read.GetProperty("placement").GetProperty("altitudeM").GetDouble().ShouldBe(900);
        Revision(read).ShouldBeGreaterThan(Revision(waiting));
        await ShouldPlaceEveryStationAsync(read.GetProperty("placement"), modelId, new()
        {
            ["cave.0"] = (0, 0, 0),
            ["cave.entrance.1"] = (10, 0, -5),
            ["cave.entrance.2"] = (20, 0, -9),
        });

        // What was read of one file is never said of another the model has been given since.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SurveyModels.Where(m => m.Id == modelId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.PlacedFileId, Guid.CreateVersion7()));
        }

        (await SyncedAsync(set, modelId)).TryGetProperty("placement", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task A_survey_read_before_its_placement_was_kept_reaches_a_phone_again_once_the_sweep_has_read_it()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SurveyModels.Where(m => m.Id == modelId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.ReaderVersion, 2)
                    .SetProperty(m => m.FileOriginX, (double?)null)
                    .SetProperty(m => m.FileOriginY, (double?)null)
                    .SetProperty(m => m.FileGridScale, (double?)null)
                    .SetProperty(m => m.PlacedFileId, (Guid?)null));
        }

        var set = await CreateSyncSetAsync(caveId);
        var first = await SyncPageAsync(set);
        first.GetProperty("models")[0].TryGetProperty("placement", out _).ShouldBeFalse();
        var cursor = first.GetProperty("nextCursor").GetString();
        (await SyncPageAsync(set, cursor)).GetProperty("models").GetArrayLength().ShouldBe(0);

        await RunSweepAsync(ProcessingJobKinds.SurveyLegDatesBackfill);
        await RunQueuedReadingAsync(modelId);

        var again = (await SyncPageAsync(set, cursor)).GetProperty("models").EnumerateArray().Single();
        again.GetProperty("id").GetGuid().ShouldBe(modelId);
        again.GetProperty("placement").GetProperty("altitudeM").GetDouble().ShouldBe(1200);
    }

    private async Task<Guid> CreateSyncSetAsync(Guid caveId)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/sync/sets/", new
        {
            name = $"Set {suffix}",
            uploadVisibility = "private",
            rootFeatureIds = new[] { caveId },
            settings = new { },
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> SyncPageAsync(Guid set, string? cursor = null)
    {
        var response = await owner.GetAsync(
            $"/api/v1/sync/sets/{set}/survey-models" + (cursor is null ? "" : $"?cursor={Uri.EscapeDataString(cursor)}"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>One model as a phone reading the stream from the beginning is handed it.</summary>
    private async Task<JsonElement> SyncedAsync(Guid set, Guid modelId) =>
        (await SyncPageAsync(set)).GetProperty("models").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == modelId);

    private static DateTimeOffset Revision(JsonElement model) => model.GetProperty("revision").GetDateTimeOffset();

    /// <summary>
    /// Works out where each point of the file is from the placement alone, by the formula the
    /// phones' contract states, and holds it against the station the reading stored: to a tenth of
    /// a millimetre on the ground and in height.
    /// </summary>
    private async Task ShouldPlaceEveryStationAsync(
        JsonElement placement, Guid modelId, Dictionary<string, (double X, double Y, double Z)> file)
    {
        double Of(string name) => placement.GetProperty(name).GetDouble();
        var turn = Of("turnDeg") * Math.PI / 180;
        var latitude = Of("latitude") * Math.PI / 180;
        const double a = 6_378_137.0;
        const double e2 = 0.00669437999014;
        var w = 1 - (e2 * Math.Sin(latitude) * Math.Sin(latitude));
        var metresPerDegreeNorth = a * (1 - e2) / Math.Pow(w, 1.5) * Math.PI / 180;
        var metresPerDegreeEast = a / Math.Sqrt(w) * Math.Cos(latitude) * Math.PI / 180;

        var stored = await PlacesAsync(modelId);
        stored.Keys.ShouldBe(file.Keys, ignoreOrder: true);
        foreach (var (name, point) in file)
        {
            var (dx, dy) = (point.X - Of("originX"), point.Y - Of("originY"));
            var east = ((dx * Math.Cos(turn)) - (dy * Math.Sin(turn))) * Of("horizontalScale");
            var north = ((dx * Math.Sin(turn)) + (dy * Math.Cos(turn))) * Of("horizontalScale");
            ((stored[name].Longitude - Of("longitude")) * metresPerDegreeEast).ShouldBe(east, 1e-4, name);
            ((stored[name].Latitude - Of("latitude")) * metresPerDegreeNorth).ShouldBe(north, 1e-4, name);
            stored[name].AltitudeM.ShouldBe(Of("altitudeM") + (point.Z - Of("originZ")), 1e-4, name);
        }
    }

    [Fact]
    public async Task Changing_where_a_survey_sits_is_for_its_caves_writers_and_is_checked()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);
        var url = $"/api/v1/survey-models/{modelId}/placement";

        using var anonymous = factory.CreateClient();
        (await anonymous.PutAsJsonAsync(url, new { sourceEpsg = 32635, originHeightM = 800 })).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        (await reader.PutAsJsonAsync(url, new { sourceEpsg = 32635, originHeightM = 800 })).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync($"/api/v1/survey-models/{Guid.NewGuid()}/placement",
                new { sourceEpsg = 32635, originHeightM = 800 })).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // Local metres need the position of the zero point; an altitude must be plausible.
        (await owner.PutAsJsonAsync(url, new { originHeightM = 800 })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync(url, new { sourceEpsg = 32635, originHeightM = 20_000 })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync(url, new { sourceEpsg = -4, originHeightM = 800 })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);

        // Nothing refused changed the model or queued anything.
        (await QueuedReadingsAsync(modelId)).ShouldBe(0);
        var unchanged = await GetModelAsync(owner, modelId);
        unchanged.GetProperty("sourceEpsg").ValueKind.ShouldBe(JsonValueKind.Null);

        // A local declaration is accepted and keeps the model drawing while it is read again.
        var moved = await owner.PutAsJsonAsync(
            url, new { originLongitude = 25.3, originLatitude = 45.6, originHeightM = 900 });
        moved.StatusCode.ShouldBe(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());
        var waiting = await moved.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("status").GetString().ShouldBe("ready");
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeTrue();
        (await QueuedReadingsAsync(modelId)).ShouldBe(1);
    }

    [Fact]
    public async Task Passages_without_a_size_are_counted_and_drawn_at_an_estimated_size_only_when_asked()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);

        // Two legs, nothing measured and nothing drawn: counted, and left as lines.
        var read = await GetModelAsync(owner, modelId);
        read.GetProperty("unsizedLegCount").GetInt32().ShouldBe(2, read.ToString());
        read.GetProperty("unsizedPassageM").GetDouble().ShouldBe(Math.Sqrt(125) + Math.Sqrt(116), 1e-6);
        read.GetProperty("estimatedLegCount").GetInt32().ShouldBe(0);
        read.GetProperty("estimatePassages").GetBoolean().ShouldBeFalse();
        read.GetProperty("meshUrl").ValueKind.ShouldBe(JsonValueKind.Null);

        var url = $"/api/v1/survey-models/{modelId}/estimated-passages";
        var asked = await owner.PutAsJsonAsync(url, new { enabled = true, diameterM = 1.5, color = "#3366CC" });
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        var waiting = await asked.Content.ReadFromJsonAsync<JsonElement>();
        waiting.GetProperty("readingAgain").GetBoolean().ShouldBeTrue();
        waiting.GetProperty("estimatedPassageColor").GetString().ShouldBe("#3366cc");

        await RunQueuedReadingAsync(modelId);

        var estimated = await GetModelAsync(owner, modelId);
        estimated.GetProperty("estimatePassages").GetBoolean().ShouldBeTrue();
        estimated.GetProperty("estimatedPassageDiameterM").GetDouble().ShouldBe(1.5);
        estimated.GetProperty("estimatedLegCount").GetInt32().ShouldBe(2, estimated.ToString());
        estimated.GetProperty("meshUrl").GetString().ShouldNotBeNullOrEmpty();
        estimated.GetProperty("triangleCount").GetInt32().ShouldBeGreaterThan(0);

        // Turned off again, the mesh made only of estimates goes with them.
        (await owner.PutAsJsonAsync(url, new { enabled = false, diameterM = 1.5, color = "#3366cc" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await RunQueuedReadingAsync(modelId);
        var off = await GetModelAsync(owner, modelId);
        off.GetProperty("estimatedLegCount").GetInt32().ShouldBe(0);
        off.GetProperty("meshUrl").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Estimating_passages_is_for_a_caves_writers_on_a_line_plot_and_is_checked()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var modelId = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(modelId);
        var url = $"/api/v1/survey-models/{modelId}/estimated-passages";
        var fine = new { enabled = true, diameterM = 1.0, color = "#e8833a" };

        using var anonymous = factory.CreateClient();
        (await anonymous.PutAsJsonAsync(url, fine)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await reader.PutAsJsonAsync(url, fine)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync($"/api/v1/survey-models/{Guid.NewGuid()}/estimated-passages", fine))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await owner.PutAsJsonAsync(url, new { enabled = true, diameterM = 0.0, color = "#e8833a" })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync(url, new { enabled = true, diameterM = 100.0, color = "#e8833a" })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync(url, new { enabled = true, diameterM = 1.0, color = "orange" })).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest);

        // A wall mesh has no legs to estimate.
        var meshId = await UploadLocalStlAsync(caveId);
        var onMesh = await owner.PutAsJsonAsync($"/api/v1/survey-models/{meshId}/estimated-passages", fine);
        onMesh.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await onMesh.Content.ReadAsStringAsync()).ShouldContain("survey_model.not_a_line_plot");

        (await QueuedReadingsAsync(modelId)).ShouldBe(0);
        (await GetModelAsync(owner, modelId)).GetProperty("estimatePassages").GetBoolean().ShouldBeFalse();
    }

    /// <summary>Puts the cave at a position, as its entrance being mapped would.</summary>
    private async Task PlaceCaveAsync(Guid caveId, double longitude, double latitude)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var feature = await db.Features.SingleAsync(f => f.Id == caveId);
        feature.Geom = new Point(longitude, latitude) { SRID = 4326 };
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_sweep_over_every_survey_is_an_operators_to_start()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"srd-adm-{suffix}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(factory, $"srd-adm-{suffix}@t.local");
        using var anonymous = factory.CreateClient();

        (await anonymous.PostAsync("/api/v1/jobs/survey-reading-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        (await reader.PostAsync("/api/v1/jobs/survey-reading-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);

        // Writing a cave's surveys is not running the installation's maintenance.
        (await owner.PostAsync("/api/v1/jobs/survey-reading-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);

        var enqueue = await admin.PostAsync("/api/v1/jobs/survey-reading-backfill", null);
        var payload = await enqueue.Content.ReadAsStringAsync();
        enqueue.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        JsonDocument.Parse(payload).RootElement.GetProperty("kind").GetString()
            .ShouldBe("survey-reading-backfill");
    }

    [Fact]
    public async Task The_sweep_queues_a_reading_for_each_line_plot_that_has_none_waiting()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);

        var read = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(read);

        var failed = await UploadAsync(caveId, "Unplaced.lox", NamedRootCave());
        await RunQueuedReadingAsync(failed, expectFailure: true);

        // Still waiting for the reading its upload queued.
        var waiting = await UploadLocalLoxAsync(caveId, NamedRootCave());

        // A wall mesh that has been converted. The bytes are never opened here: what is under
        // test is that the sweep passes over the format, whatever state the model is in.
        var mesh = await UploadAsync(caveId, "Walls.stl", [0, 1, 2, 3], DeclareOrigin);
        await SetStatusAsync(mesh, SurveyModelStatus.Ready);
        (await QueuedOfKindAsync(ProcessingJobKinds.SurveyMesh, mesh)).ShouldBe(1);

        await RunSweepAsync();

        (await QueuedReadingsAsync(read)).ShouldBe(1);
        (await QueuedReadingsAsync(failed)).ShouldBe(1);
        // The one that has been read goes on saying so, and goes on holding its rows, for as long
        // as the queue takes to reach it; the one that holds nothing is waiting.
        (await StatusAsync(read)).ShouldBe(SurveyModelStatus.Ready);
        (await CountRowsAsync(read)).ShouldBe((Stations: 3, Shots: 2));
        (await StatusAsync(failed)).ShouldBe(SurveyModelStatus.Pending);

        // Nothing queued behind the reading that was already there, and nothing for the mesh.
        (await QueuedReadingsAsync(waiting)).ShouldBe(1);
        (await QueuedOfKindAsync(ProcessingJobKinds.SurveyMesh, mesh)).ShouldBe(1);
        (await QueuedReadingsAsync(mesh)).ShouldBe(0);
        (await StatusAsync(mesh)).ShouldBe(SurveyModelStatus.Ready);

        // A sweep is nobody's request: the queue writes to whoever asked, once per job.
        (await RequestersOfQueuedReadingsAsync(read)).ShouldBe(new Guid?[] { null });

        // Started again before the queue has been worked through, it adds nothing.
        await RunSweepAsync();
        (await QueuedReadingsAsync(read)).ShouldBe(1);
        (await QueuedReadingsAsync(failed)).ShouldBe(1);
        (await QueuedReadingsAsync(waiting)).ShouldBe(1);

        // And what it queued is a reading like any other: it runs, and the model is read.
        await RunQueuedReadingAsync(read);
        (await StatusAsync(read)).ShouldBe(SurveyModelStatus.Ready);
        (await CountRowsAsync(read)).ShouldBe((Stations: 3, Shots: 2));
    }

    [Fact]
    public async Task The_sweep_passes_over_the_survex_model_an_upload_keeps_beside_its_therion_model()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);

        // One compile's two models: the .lox read, the .3d kept beside it unread, ready and with
        // nothing queued — as the upload stores them.
        var compiled = await UploadAsync(caveId, "Compiled.lox", UndatedLoxOfDatedSurvex(), DeclareOrigin);
        var companion = await UploadAsync(caveId, "Compiled.3d", DatedSurvex(), DeclareOrigin);
        await FileUnderOneSurveyUploadAsync(caveId, compiled, companion);
        await RunQueuedReadingAsync(compiled);
        await KeepUnreadAsync(companion);

        // An upload whose compile stored no Therion model: its .3d is its line plot, and is read.
        var onlyPlot = await UploadAsync(caveId, "Only.3d", DatedSurvex(), DeclareOrigin);
        await FileUnderOneSurveyUploadAsync(caveId, onlyPlot);
        await RunQueuedReadingAsync(onlyPlot);

        // A .3d uploaded by hand belongs to no upload's compile, and is read.
        var byHand = await UploadAsync(caveId, "ByHand.3d", DatedSurvex(), DeclareOrigin);
        await RunQueuedReadingAsync(byHand);

        await RunSweepAsync();

        (await QueuedReadingsAsync(compiled)).ShouldBe(1);
        (await QueuedReadingsAsync(onlyPlot)).ShouldBe(1);
        (await QueuedReadingsAsync(byHand)).ShouldBe(1);
        (await QueuedReadingsAsync(companion)).ShouldBe(0);
        (await CountRowsAsync(companion)).ShouldBe((Stations: 0, Shots: 0));

        // The .lox it did queue still takes its legs' days from the companion it left alone.
        await RunQueuedReadingAsync(compiled);
        (await DaysAsync(compiled)).ShouldBe([LegDay, LegDay, null], ignoreOrder: true);
    }

    /// <summary>
    /// Leaves a model as a survey upload leaves the Survex model beside a Therion one: ready, with
    /// no reading queued and none held.
    /// </summary>
    private async Task KeepUnreadAsync(Guid modelId)
    {
        foreach (var job in await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId))
        {
            await SetJobStatusAsync(job.Id, ProcessingJobStatus.Succeeded);
        }

        await SetStatusAsync(modelId, SurveyModelStatus.Ready);
        (await CountRowsAsync(modelId)).ShouldBe((Stations: 0, Shots: 0));
    }

    [Fact]
    public async Task A_survex_survey_keeps_the_day_each_leg_was_surveyed_and_a_therion_one_has_none()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var survex = await UploadAsync(caveId, "Dated.3d", DatedSurvex(), DeclareOrigin);
        await RunQueuedReadingAsync(survex);
        var lox = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(lox);

        (await DaysAsync(survex)).ShouldBe([LegDay, LegDay, null], ignoreOrder: true);
        (await DaysAsync(lox)).ShouldAllBe(day => day == null);

        // And the legs a cave is measured and drawn from carry them.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var legs = await SilexGis.Infrastructure.Surveys.SurveySegmentSql.ForModelAsync(db, survex, CancellationToken.None);
        legs.Select(leg => leg.SurveyedOn).ShouldBe([LegDay, LegDay, null], ignoreOrder: true);
    }

    [Fact]
    public async Task The_sweep_over_survey_dates_is_an_operators_to_start()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"sld-adm-{suffix}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(factory, $"sld-adm-{suffix}@t.local");
        using var anonymous = factory.CreateClient();

        (await anonymous.PostAsync("/api/v1/jobs/survey-leg-dates-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        (await reader.PostAsync("/api/v1/jobs/survey-leg-dates-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);
        (await owner.PostAsync("/api/v1/jobs/survey-leg-dates-backfill", null)).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);

        var enqueue = await admin.PostAsync("/api/v1/jobs/survey-leg-dates-backfill", null);
        var payload = await enqueue.Content.ReadAsStringAsync();
        enqueue.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        JsonDocument.Parse(payload).RootElement.GetProperty("kind").GetString().ShouldBe("survey-leg-dates-backfill");
    }

    [Fact]
    public async Task The_sweep_over_survey_dates_reads_again_exactly_the_surveys_an_older_reader_read()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);

        // Read before the dates were kept: the same file, its legs' days taken off and its
        // version set back as an older reading left them.
        var older = await UploadAsync(caveId, "Older.3d", DatedSurvex(), DeclareOrigin);
        await RunQueuedReadingAsync(older);
        await ForgetDaysAsync(older);
        await SetReaderVersionAsync(older, 0);

        // A .lox an older reader read: it gains no dates, but it is an older reader's answer.
        var olderLox = await UploadLocalLoxAsync(caveId, NamedRootCave());
        await RunQueuedReadingAsync(olderLox);
        await SetReaderVersionAsync(olderLox, 0);

        var current = await UploadAsync(caveId, "Current.3d", DatedSurvex(), DeclareOrigin);
        await RunQueuedReadingAsync(current);

        // Read by the present reader from a file that dates none of its legs: before the version
        // was recorded this one was read again on every run, for nothing.
        var dateless = await UploadAsync(caveId, "Dateless.3d", DatelessSurvex(), DeclareOrigin);
        await RunQueuedReadingAsync(dateless);
        (await DaysAsync(dateless)).ShouldAllBe(day => day == null);

        // Still waiting for the reading its upload queued: it has no version yet.
        var waiting = await UploadAsync(caveId, "Waiting.3d", DatedSurvex(), DeclareOrigin);

        await RunSweepAsync(ProcessingJobKinds.SurveyLegDatesBackfill);

        (await QueuedReadingsAsync(older)).ShouldBe(1);
        (await QueuedReadingsAsync(olderLox)).ShouldBe(1);
        (await QueuedReadingsAsync(current)).ShouldBe(0);
        (await QueuedReadingsAsync(dateless)).ShouldBe(0);
        (await QueuedReadingsAsync(waiting)).ShouldBe(1);
        (await RequestersOfQueuedReadingsAsync(older)).ShouldBe(new Guid?[] { null });

        // The survey goes on answering from the reading it holds while it waits.
        (await StatusAsync(older)).ShouldBe(SurveyModelStatus.Ready);
        (await CountRowsAsync(older)).Shots.ShouldBe(3);

        // Started again before the queue has been worked through, it adds nothing.
        await RunSweepAsync(ProcessingJobKinds.SurveyLegDatesBackfill);
        (await QueuedReadingsAsync(older)).ShouldBe(1);

        // The reading it queued puts the days back and records the present reader, and the survey
        // is passed over from then on.
        await RunQueuedReadingAsync(older);
        await RunQueuedReadingAsync(olderLox);
        (await DaysAsync(older)).ShouldBe([LegDay, LegDay, null], ignoreOrder: true);
        (await ReaderVersionAsync(older)).ShouldBe(SurveyModelReading.ReaderVersion);
        (await ReaderVersionAsync(olderLox)).ShouldBe(SurveyModelReading.ReaderVersion);
        await RunSweepAsync(ProcessingJobKinds.SurveyLegDatesBackfill);
        (await QueuedReadingsAsync(older)).ShouldBe(0);
        (await QueuedReadingsAsync(olderLox)).ShouldBe(0);
    }

    [Fact]
    public async Task A_survey_an_older_reader_read_says_so_and_is_counted_for_an_operator()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var older = await UploadAsync(caveId, "Older.3d", DatedSurvex(), DeclareOrigin);
        var waiting = await UploadAsync(caveId, "Waiting.3d", DatedSurvex(), DeclareOrigin);

        // Not yet read: no version, and nothing an older reader did.
        var unread = await ModelJsonAsync(waiting);
        unread.GetProperty("readerVersion").ValueKind.ShouldBe(JsonValueKind.Null);
        unread.GetProperty("readByOlderReader").GetBoolean().ShouldBeFalse();

        await RunQueuedReadingAsync(older);
        var read = await ModelJsonAsync(older);
        read.GetProperty("readerVersion").GetInt32().ShouldBe(SurveyModelReading.ReaderVersion);
        read.GetProperty("readByOlderReader").GetBoolean().ShouldBeFalse();

        await SetReaderVersionAsync(older, 0);
        (await ModelJsonAsync(older)).GetProperty("readByOlderReader").GetBoolean().ShouldBeTrue();

        // The count is an operator's, like the sweep: one with Read on the Jobs domain.
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"srv-adm-{suffix}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(factory, $"srv-adm-{suffix}@t.local");
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/jobs/survey-leg-dates-backfill/due")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await owner.GetAsync("/api/v1/jobs/survey-leg-dates-backfill/due")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Other tests share the installation, so the counts are at least this test's own.
        var due = await DueAsync(admin);
        due.GetProperty("readerVersion").GetInt32().ShouldBe(SurveyModelReading.ReaderVersion);
        due.GetProperty("readByOlderReader").GetInt32().ShouldBeGreaterThanOrEqualTo(1);

        await RunSweepAsync(ProcessingJobKinds.SurveyLegDatesBackfill);
        (await DueAsync(admin)).GetProperty("readingQueued").GetInt32().ShouldBeGreaterThanOrEqualTo(1);

        await RunQueuedReadingAsync(older);
        (await ModelJsonAsync(older)).GetProperty("readByOlderReader").GetBoolean().ShouldBeFalse();
    }

    private async Task<JsonElement> ModelJsonAsync(Guid modelId)
    {
        var response = await owner.GetAsync($"/api/v1/survey-models/{modelId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> DueAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/jobs/survey-leg-dates-backfill/due");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Sets the version a model says its rows were read by, as an older reading left it.</summary>
    private async Task SetReaderVersionAsync(Guid modelId, int? version)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.SurveyModels.Where(m => m.Id == modelId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.ReaderVersion, version));
    }

    private async Task<int?> ReaderVersionAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyModels.AsNoTracking().Where(m => m.Id == modelId).Select(m => m.ReaderVersion).SingleAsync();
    }

    /// <summary>The legs of <see cref="DatedSurvex"/>, none of them given a day.</summary>
    private static byte[] DatelessSurvex()
    {
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Station[] stations =
        [
            new("s0", 0, 0, 0), new("s1", 10, 0, -2), new("s2", 20, 4, -5),
        ];
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Leg Leg(int from, int to) =>
            new((stations[from].X, stations[from].Y, stations[from].Z), (stations[to].X, stations[to].Y, stations[to].Z));
        return SilexGis.Infrastructure.Surveys.InventedSurveyFile.Survex3d(stations, [Leg(0, 1), Leg(1, 2)], []);
    }

    [Fact]
    public async Task A_therion_survey_an_upload_compiled_takes_its_legs_days_from_the_survex_file_of_the_same_compile()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);

        // The two files one compile writes: the .lox has nowhere for a date, the .3d dates its legs.
        var compiled = await UploadAsync(caveId, "Compiled.lox", UndatedLoxOfDatedSurvex(), DeclareOrigin);
        var partner = await UploadAsync(caveId, "Compiled.3d", DatedSurvex(), DeclareOrigin);
        await FileUnderOneSurveyUploadAsync(caveId, compiled, partner);

        // The same .lox uploaded by hand, beside a dated .3d of the same cave: nothing says the two
        // are one survey, so it takes nothing from it.
        var byHand = await UploadAsync(caveId, "ByHand.lox", UndatedLoxOfDatedSurvex(), DeclareOrigin);

        await RunQueuedReadingAsync(compiled);
        await RunQueuedReadingAsync(byHand);

        (await DaysAsync(compiled)).ShouldBe([LegDay, LegDay, null], ignoreOrder: true);
        (await DaysAsync(byHand)).ShouldAllBe(day => day == null);
        (await ReaderVersionAsync(compiled)).ShouldBe(SurveyModelReading.ReaderVersion);
    }

    [Fact]
    public async Task A_therion_survey_whose_survex_partner_cannot_be_read_is_read_without_days()
    {
        var caveId = await CreateCaveAsync(locationProtected: false);
        var compiled = await UploadAsync(caveId, "Compiled.lox", UndatedLoxOfDatedSurvex(), DeclareOrigin);
        var partner = await UploadAsync(caveId, "Compiled.3d", DatedSurvex(), DeclareOrigin);
        await FileUnderOneSurveyUploadAsync(caveId, compiled, partner);
        await BreakStoredFileAsync(partner);

        await RunQueuedReadingAsync(compiled);

        (await StatusAsync(compiled)).ShouldBe(SurveyModelStatus.Ready);
        (await CountRowsAsync(compiled)).Shots.ShouldBe(3);
        (await DaysAsync(compiled)).ShouldAllBe(day => day == null);
    }

    /// <summary>The legs of <see cref="DatedSurvex"/> as a Therion .lox, which carries no dates.</summary>
    private static byte[] UndatedLoxOfDatedSurvex()
    {
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Station[] stations =
        [
            new("s0", 0, 0, 0), new("s1", 10, 0, -2), new("s2", 20, 4, -5), new("s3", 25, 12, -9),
        ];
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Leg Leg(int from, int to) =>
            new((stations[from].X, stations[from].Y, stations[from].Z), (stations[to].X, stations[to].Y, stations[to].Z));
        return SilexGis.Infrastructure.Surveys.InventedSurveyFile.Lox(stations, [Leg(0, 1), Leg(1, 2), Leg(2, 3)]);
    }

    /// <summary>
    /// Files two models under one invented survey upload, as the upload's compile stores the .lox
    /// and the .3d it produced.
    /// </summary>
    private async Task FileUnderOneSurveyUploadAsync(Guid caveId, params Guid[] modelIds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ownerId = await db.Users.Where(u => u.Email == $"srd-own-{suffix}@t.local").Select(u => u.Id).SingleAsync();
        var survey = new SilexGis.Domain.Entities.CaveSurvey
        {
            CaveFeatureId = caveId,
            Title = "Invented survey",
            Source = SurveyOrigin.TopoDroid,
            ExternalKey = $"compiled-{Guid.NewGuid():N}",
        };
        var batch = new UploadBatch { StartedByUserId = ownerId, Source = UploadSource.Interactive, Label = "invented survey upload" };
        var version = DateTimeOffset.UtcNow;
        var upload = new SurveyUpload
        {
            CaveFeatureId = caveId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.TopoDroid,
            SurveyTitle = "Invented survey",
            VersionAt = version,
            RequestedBy = ownerId,
            ExpiresAt = version.AddHours(24),
        };
        db.AddRange(survey, batch, upload);
        await db.SaveChangesAsync();
        await db.SurveyModels.Where(m => modelIds.Contains(m.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.SurveyUploadId, upload.Id));
    }

    /// <summary>Overwrites the stored bytes of a model's file with something no reader accepts.</summary>
    private async Task BreakStoredFileAsync(Guid modelId)
    {
        Guid fileId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            fileId = await db.SurveyModels.Where(m => m.Id == modelId).Select(m => m.FileId).SingleAsync();
        }

        await File.WriteAllBytesAsync(await AbsolutePathOfAsync(fileId), "not a survey"u8.ToArray());
    }

    /// <summary>The day the first two legs of <see cref="DatedSurvex"/> are said to have been surveyed.</summary>
    private static readonly DateOnly LegDay = new(2003, 8, 14);

    /// <summary>
    /// Three invented legs as a Survex file in plain metres: two surveyed on one day, the third on
    /// none.
    /// </summary>
    private static byte[] DatedSurvex()
    {
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Station[] stations =
        [
            new("s0", 0, 0, 0), new("s1", 10, 0, -2), new("s2", 20, 4, -5), new("s3", 25, 12, -9),
        ];
        SilexGis.Infrastructure.Surveys.InventedSurveyFile.Leg Leg(int from, int to, DateOnly? day) =>
            new((stations[from].X, stations[from].Y, stations[from].Z), (stations[to].X, stations[to].Y, stations[to].Z), Date: day);
        return SilexGis.Infrastructure.Surveys.InventedSurveyFile.Survex3d(
            stations, [Leg(0, 1, LegDay), Leg(1, 2, LegDay), Leg(2, 3, null)], []);
    }

    private async Task<List<DateOnly?>> DaysAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyShots.AsNoTracking().Where(s => s.SurveyModelId == modelId).Select(s => s.SurveyedOn).ToListAsync();
    }

    /// <summary>Takes the days off a model's legs, as a reading made before they were kept left them.</summary>
    private async Task ForgetDaysAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.SurveyShots.Where(s => s.SurveyModelId == modelId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.SurveyedOn, (DateOnly?)null));
    }

    /// <summary>
    /// A survey tree two levels deep with a named root: one station in the root survey and two in
    /// a sub-survey. Invented, and the smallest file whose root survey has a name to record.
    /// </summary>
    private static byte[] NamedRootCave(double eastOffset = 0, double northOffset = 0)
    {
        var model = new CaveModel
        {
            SourceFormat = CaveSourceFormat.Lox,
            Surveys =
            [
                new CaveSurvey(Id: 1, ParentId: 1, Name: "cave", Title: null),
                new CaveSurvey(Id: 2, ParentId: 1, Name: "entrance", Title: null),
            ],
            Stations =
            [
                new CaveStation { Id = 1, SurveyId = 1, Name = "0", Position = new CaveVector3(eastOffset, northOffset, 0) },
                new CaveStation { Id = 2, SurveyId = 2, Name = "1", Position = new CaveVector3(eastOffset + 10, northOffset, -5) },
                new CaveStation { Id = 3, SurveyId = 2, Name = "2", Position = new CaveVector3(eastOffset + 20, northOffset, -9) },
            ],
            Shots =
            [
                new CaveShot { FromStationId = 1, ToStationId = 2, SurveyId = 1 },
                new CaveShot { FromStationId = 2, ToStationId = 3, SurveyId = 1 },
            ],
        };

        return LoxWriter.Write(model);
    }

    private async Task ShouldBeRefusedAsInProgressAsync(Guid modelId)
    {
        var refused = await owner.PostAsync($"/api/v1/survey-models/{modelId}/reading", null);
        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()
            .ShouldBe("survey_model.reading_in_progress");
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Reading Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> UploadAsync(
        Guid caveId, string fileName, byte[] bytes, Action<MultipartFormDataContent>? declare = null)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        declare?.Invoke(form);
        var created = await owner.PostAsync($"/api/v1/caves/{caveId}/survey-models", form);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static void DeclareOrigin(MultipartFormDataContent form)
    {
        form.Add(new StringContent("25.2"), "originLongitude");
        form.Add(new StringContent("45.5"), "originLatitude");
        form.Add(new StringContent("1200"), "originHeightM");
    }

    /// <summary>Uploads a survey in plain metres with the position of its zero point declared.</summary>
    private Task<Guid> UploadLocalLoxAsync(Guid caveId, byte[] bytes) =>
        UploadAsync(caveId, "Local.lox", bytes, DeclareOrigin);

    /// <summary>
    /// Uploads an invented wall mesh — two triangles, twenty metres across, in plain metres about
    /// their own zero point — with the position of that point declared.
    /// </summary>
    private Task<Guid> UploadLocalStlAsync(Guid caveId)
    {
        (float X, float Y, float Z)[][] triangles =
        [
            [(-10, -10, 0), (10, -10, 0), (-10, 10, -5)],
            [(10, -10, 0), (10, 10, -5), (-10, 10, -5)],
        ];

        var bytes = new byte[84 + (triangles.Length * 50)];
        BitConverter.TryWriteBytes(bytes.AsSpan(80), triangles.Length);
        for (var t = 0; t < triangles.Length; t++)
        {
            for (var corner = 0; corner < 3; corner++)
            {
                // Twelve bytes of exporter face normal are left zero; the reader recomputes it.
                var at = 84 + (t * 50) + 12 + (corner * 12);
                BitConverter.TryWriteBytes(bytes.AsSpan(at), triangles[t][corner].X);
                BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), triangles[t][corner].Y);
                BitConverter.TryWriteBytes(bytes.AsSpan(at + 8), triangles[t][corner].Z);
            }
        }

        return UploadAsync(caveId, "Walls.stl", bytes, DeclareOrigin);
    }

    /// <summary>The model as the cave's own list answers it.</summary>
    private async Task<JsonElement> ListedAsync(Guid caveId, Guid modelId)
    {
        var response = await owner.GetAsync($"/api/v1/caves/{caveId}/survey-models");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(m => m.GetProperty("id").GetGuid() == modelId);
    }

    /// <summary>The files derived from one stored file, with where the store keeps each.</summary>
    private async Task<List<(Guid Id, string AbsolutePath)>> DerivedFromAsync(Guid uploadId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var files = await db.StoredFiles.AsNoTracking()
            .Where(f => f.ConvertedFromFileId == uploadId)
            .Select(f => new { f.Id, f.StoragePath })
            .ToListAsync();
        return [.. files.Select(f => (f.Id, store.GetAbsolutePath(f.StoragePath)))];
    }

    private async Task<string> AbsolutePathOfAsync(Guid fileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        return store.GetAbsolutePath(
            await db.StoredFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => f.StoragePath).SingleAsync());
    }

    private async Task<Guid?> ConvertedFileIdAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyModels.AsNoTracking()
            .Where(m => m.Id == modelId).Select(m => m.ConvertedFileId).SingleAsync();
    }

    private async Task<ProcessingJob> JobAsync(long jobId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.ProcessingJobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
    }

    private async Task SetJobStatusAsync(long jobId, ProcessingJobStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.ProcessingJobs.Where(j => j.Id == jobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, status));
    }

    private static async Task<JsonElement> GetModelAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/api/v1/survey-models/{id}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<JsonElement>> CenterlinesOfAsync(Guid caveId)
    {
        var response = await owner.GetAsync($"/api/v1/caves/{caveId}/centerlines");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
    }

    /// <summary>Where each station of a model is stored, by its stored name.</summary>
    private async Task<Dictionary<string, (double Longitude, double Latitude, double AltitudeM)>> PlacesAsync(
        Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var stations = await db.SurveyStations.AsNoTracking()
            .Where(s => s.SurveyModelId == modelId)
            .ToListAsync();
        return stations.ToDictionary(
            s => s.Name,
            s => (s.Position.X, s.Position.Y, s.Position.Z));
    }

    private async Task<(int Stations, int Shots)> CountRowsAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return (
            await db.SurveyStations.CountAsync(s => s.SurveyModelId == modelId),
            await db.SurveyShots.CountAsync(s => s.SurveyModelId == modelId));
    }

    private async Task<string?> RootSurveyNameAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyModels.AsNoTracking()
            .Where(m => m.Id == modelId).Select(m => m.RootSurveyName).SingleAsync();
    }

    private async Task<SurveyModelStatus> StatusAsync(Guid modelId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyModels.AsNoTracking()
            .Where(m => m.Id == modelId).Select(m => m.Status).SingleAsync();
    }

    private async Task SetStatusAsync(Guid modelId, SurveyModelStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.SurveyModels.Where(m => m.Id == modelId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status));
    }

    /// <summary>The queued jobs of one kind that are for one model.</summary>
    private async Task<List<ProcessingJob>> QueuedForAsync(string kind, Guid modelId) =>
        [.. (await QueuedJob.OfKindAsync(factory.Services, kind))
            .Where(j => j.Status == ProcessingJobStatus.Queued)
            .Where(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)
                ?.SurveyModelId == modelId)];

    private async Task<int> QueuedOfKindAsync(string kind, Guid modelId) =>
        (await QueuedForAsync(kind, modelId)).Count;

    private Task<int> QueuedReadingsAsync(Guid modelId) =>
        QueuedOfKindAsync(ProcessingJobKinds.SurveyGraph, modelId);

    private async Task<List<Guid?>> RequestersOfQueuedReadingsAsync(Guid modelId) =>
        [.. (await QueuedForAsync(ProcessingJobKinds.SurveyGraph, modelId)).Select(j => j.RequestedBy)];

    /// <summary>
    /// Runs the one reading waiting for a model, the way the background worker would: claimed
    /// first, so that it is the job that was queued which runs and not a second one made here.
    /// </summary>
    private Task RunQueuedReadingAsync(Guid modelId, bool expectFailure = false) =>
        RunQueuedAsync(ProcessingJobKinds.SurveyGraph, modelId, expectFailure);

    private async Task RunQueuedAsync(string kind, Guid modelId, bool expectFailure = false)
    {
        var mine = await QueuedForAsync(kind, modelId);
        mine.ShouldHaveSingleItem();

        try
        {
            await QueuedJob.RunAsync(factory.Services, mine[0].Id);
        }
        catch (Exception) when (expectFailure)
        {
            // The handler records the reason on the model and rethrows so the failure is recorded
            // against the job too; what the test looks at is the record it left on the model.
        }
    }

    /// <summary>Runs a sweep directly, standing in for the worker picking up what an operator queued.</summary>
    private async Task RunSweepAsync(string kind = ProcessingJobKinds.SurveyReadingBackfill)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
            .Single(h => h.Kind == kind);
        await handler.ExecuteAsync(new ProcessingJob { Kind = kind }, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        reader?.Dispose();
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }
}
