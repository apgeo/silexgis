// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The reading of a published SQL export into the link's evidence: what it writes, when it reads
/// nothing again, how every failure ends — never "reading", never retried for a file that will fail
/// the same way — and how it waits for the model whose surveys it filters by.
/// </summary>
/// <remarks>
/// Publications go through the route and their job; the reading is its own job, run as the queue
/// would. Every export is written by the test in the compiler's form, with invented names.
/// </remarks>
public sealed class PipelineDataReadTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly byte[] TwoSessions = InventedSqlExport.Of(
        new InventedSqlExport.Session("upper", "2024-08-03", 15.5m, "Ion A.", "Maria Ionescu"),
        new InventedSqlExport.Session("lower", "2024-08-04", 7m, "Ion A."));

    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_allowed_export_is_read_into_the_names_and_sessions_its_survey_gives()
    {
        await AllowAsync("main");
        await PublishAsync(TwoSessions);

        await RunReadingsAsync();

        var state = await StateAsync();
        state.Status.ShouldBe(PipelineDataStatus.Ready);
        state.ErrorCode.ShouldBeNull();
        state.Sha256.ShouldNotBeNull();
        state.ReadAt.ShouldNotBeNull();
        state.FilterModelId.ShouldBeNull();
        JsonDocument.Parse(state.Counts).RootElement.GetProperty("mayIncludeOtherSurveys").GetBoolean().ShouldBeFalse("the link has no other target");
        (await PeopleAsync()).Select(p => (p.Given, p.Surname, p.Present)).OrderBy(p => p.Given)
            .ShouldBe([("Ion", "A.", true), ("Maria", "Ionescu", true)]);
        var sessions = await SessionsAsync();
        sessions.Select(s => (s.SurveyFullName, s.TopoDate, s.LengthM)).OrderBy(s => s.SurveyFullName)
            .ShouldBe([("invented.lower", new DateOnly(2024, 8, 4), 7.00m), ("invented.upper", new DateOnly(2024, 8, 3), 15.50m)]);
        var team = await world.World.DbAsync(db => db.PipelineSurveySessionPeople.AsNoTracking()
            .CountAsync(sp => db.PipelineSurveySessions.Any(s => s.Id == sp.PipelineSurveySessionId && s.PipelineProjectId == world.LinkId)));
        team.ShouldBe(3);
    }

    [Fact]
    public async Task The_same_file_read_twice_changes_nothing_and_reading_again_by_hand_reads()
    {
        await AllowAsync("main");
        await PublishAsync(TwoSessions);
        await RunReadingsAsync();
        var first = await StateAsync();

        await world.World.DbAsync(async db =>
        {
            var state = await PipelineDataReads.StateAsync(db, world.LinkId, "main", CancellationToken.None);
            PipelineDataReads.Queue(db, state, first.PipelinePublicationId!.Value, again: false);
            await db.SaveChangesAsync();
        });
        await RunReadingsAsync();
        var skipped = await StateAsync();
        skipped.Status.ShouldBe(PipelineDataStatus.Ready);
        skipped.ReadAt.ShouldBe(first.ReadAt, "the same file, model and stamp: not read again");

        var asked = await world.World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/read", null);
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        (await StateAsync()).Status.ShouldBe(PipelineDataStatus.Queued);
        await RunReadingsAsync();
        var again = await StateAsync();
        again.Status.ShouldBe(PipelineDataStatus.Ready);
        again.ReadAt.ShouldNotBe(first.ReadAt, "asked by a person: read whatever the key says");
    }

    [Fact]
    public async Task Every_refusal_of_the_reader_ends_failed_with_its_code_is_not_retried_and_never_leaves_reading()
    {
        await AllowAsync("main");
        var refusals = new (byte[] File, string Code)[]
        {
            ([0x69, 0x6e, 0xff, 0xfe, 0x0a], DataOutCodes.Data.ExportUnreadable),
            (Encoding.UTF8.GetBytes("insert into PERSON values (1, 'Ion', 'A.\0');\n"), DataOutCodes.Data.ExportUnreadable),
            (Encoding.UTF8.GetBytes("insert into SURVEY values (1, 2, 'a', 'a', NULL);\ninsert into SURVEY values (2, 1, 'b', 'b', NULL);\n"), DataOutCodes.Data.ExportUnreadable),
            (Encoding.UTF8.GetBytes("create table SHOT (ID integer);\n"), DataOutCodes.Data.ExportEmpty),
        };
        foreach (var (file, code) in refusals)
        {
            await PublishAsync(file);
            var jobs = await RunReadingsAsync();

            var state = await StateAsync();
            state.Status.ShouldBe(PipelineDataStatus.Failed, code);
            state.ErrorCode.ShouldBe(code);
            jobs.ShouldAllBe(j => j.Status == ProcessingJobStatus.Succeeded && j.Attempts == 1);
            (await QueuedReadingsAsync()).ShouldBeEmpty("a refusal is the file's answer; it is not tried again");
        }
    }

    [Fact]
    public async Task A_file_gone_from_the_build_store_ends_failed_with_its_own_code()
    {
        await AllowAsync("main");
        await PublishAsync(TwoSessions);
        var sha = await world.World.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.OutputId == "db" && db.PipelineReleases.Any(r => r.Id == o.PipelineReleaseId && r.PipelineProjectId == world.LinkId))
            .Select(o => o.Sha256).SingleAsync());
        var store = world.Services.GetRequiredService<PipelineArtefactStore>();
        File.Delete(store.BlobPath(sha));
        store.Holds(sha, TwoSessions.Length).ShouldBeFalse("the blob is deleted");

        await RunReadingsAsync();

        var state = await StateAsync();
        state.Status.ShouldBe(PipelineDataStatus.Failed);
        state.ErrorCode.ShouldBe(DataOutCodes.Data.FilesGone);
    }

    [Fact]
    public async Task An_exception_inside_the_replace_ends_failed_with_the_reading_code_and_keeps_the_evidence_before_it()
    {
        await AllowAsync("main");
        await PublishAsync(TwoSessions);
        await RunReadingsAsync();
        var before = await SessionsAsync();

        await RefuseNewSessionsAsync("P0001");
        try
        {
            await PublishAsync(InventedSqlExport.Of(new InventedSqlExport.Session("third", "2024-09-01", 3m, "Ana B.")));
            var jobs = await RunReadingsAsync();

            var state = await StateAsync();
            state.Status.ShouldBe(PipelineDataStatus.Failed);
            state.ErrorCode.ShouldBe(DataOutCodes.Data.ReadFailed);
            jobs.ShouldAllBe(j => j.Status == ProcessingJobStatus.Succeeded);
            (await QueuedReadingsAsync()).ShouldBeEmpty();
            (await SessionsAsync()).Select(s => s.Id).Order().ShouldBe(before.Select(s => s.Id).Order(), "a failed reading leaves the evidence as it was");
        }
        finally
        {
            await AcceptNewSessionsAsync();
        }
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached_for_a_moment_is_retried_with_the_state_queued_and_then_fails()
    {
        await AllowAsync("main");
        await PublishAsync(TwoSessions);
        await RefuseNewSessionsAsync("40001");
        try
        {
            var job = (await QueuedReadingsAsync()).ShouldHaveSingleItem();
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await Should.ThrowAsync<Exception>(() => QueuedJob.RunAsync(world.Services, job.Id));
                var state = await StateAsync();
                if (attempt < 3)
                {
                    state.Status.ShouldBe(PipelineDataStatus.Queued, $"attempt {attempt} is tried again");
                    state.ErrorCode.ShouldBeNull();

                    // As the queue puts a job back after a failure in passing.
                    await world.World.DbAsync(db => db.ProcessingJobs.Where(j => j.Id == job.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Queued).SetProperty(j => j.CompletedAt, (DateTimeOffset?)null)));
                }
                else
                {
                    state.Status.ShouldBe(PipelineDataStatus.Failed);
                    state.ErrorCode.ShouldBe(DataOutCodes.Data.ReadFailed);
                }
            }
        }
        finally
        {
            await AcceptNewSessionsAsync();
        }
    }

    [Fact]
    public async Task An_export_read_before_its_model_keeps_everything_and_is_read_again_when_the_models_reading_ends()
    {
        await AllowAsync("main");
        var model = await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: false));
        await world.World.DbAsync(async db =>
        {
            db.PipelineSurveySessions.Add(new PipelineSurveySession
            {
                PipelineProjectId = world.LinkId,
                TargetId = "main",
                SessionKey = "invented.gone|2020-01-01|1",
                SurveyFullName = "invented.gone",
                Present = true,
            });
            await db.SaveChangesAsync();
        });
        await PublishAsync(TwoSessions, "other");

        await RunReadingsAsync();
        var early = await StateAsync();
        early.Status.ShouldBe(PipelineDataStatus.Ready);
        early.FilterModelId.ShouldBeNull();
        early.FilterModelReadAt.ShouldBeNull();
        JsonDocument.Parse(early.Counts).RootElement.GetProperty("mayIncludeOtherSurveys").GetBoolean().ShouldBeTrue();
        (await SessionsAsync()).Select(s => s.SurveyFullName).Order()
            .ToArray().ShouldBe(new[] { "invented.gone", "invented.lower", "invented.upper" }, customMessage: "nothing is taken as gone before the model is read");

        // The model's reading ends, with stations of the upper survey alone, and tells its observers.
        await world.World.DbAsync(db => InventedSqlExport.ReadAsync(db, model.Id, "invented.upper"));
        await using (var scope = world.Services.CreateAsyncScope())
        {
            foreach (var observer in scope.ServiceProvider.GetServices<ISurveyModelReadObserver>())
            {
                await observer.ReadEndedAsync(model.Id, succeeded: true, CancellationToken.None);
            }
        }

        (await QueuedReadingsAsync()).Count.ShouldBe(1, "the end of the model's reading queues the export's again");
        await RunReadingsAsync();
        var filtered = await StateAsync();
        filtered.FilterModelId.ShouldBe(model.Id);
        filtered.FilterModelReadAt.ShouldNotBeNull();
        JsonDocument.Parse(filtered.Counts).RootElement.GetProperty("mayIncludeOtherSurveys").GetBoolean().ShouldBeFalse();
        (await SessionsAsync()).Select(s => s.SurveyFullName).ShouldBe(["invented.upper"]);
        (await PeopleAsync()).Select(p => p.Given).Order().ShouldBe(["Ion", "Maria"]);
    }

    [Fact]
    public async Task Of_several_targets_the_sessions_outside_the_targets_model_are_left_out_and_counted()
    {
        await AllowAsync("main");
        await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, "invented.lower"));
        await PublishAsync(TwoSessions, "other");

        await RunReadingsAsync();

        (await SessionsAsync()).Select(s => s.SurveyFullName).ShouldBe(["invented.lower"]);
        (await PeopleAsync()).Select(p => p.Given).ShouldBe(["Ion"], "Maria surveys only the upper survey");
        var target = await TargetAsync();
        target.GetProperty("sessions").GetInt32().ShouldBe(1);
        target.GetProperty("leftOut").GetInt32().ShouldBe(1);
        target.GetProperty("mayIncludeOtherSurveys").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_only_targets_sessions_are_all_kept_whatever_surveys_its_model_names()
    {
        await AllowAsync("main");
        await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, "invented"));
        await PublishAsync(TwoSessions);

        await RunReadingsAsync();

        (await SessionsAsync()).Select(s => s.SurveyFullName).ShouldBe(["invented.lower", "invented.upper"]);
        var target = await TargetAsync();
        target.GetProperty("leftOut").GetInt32().ShouldBe(0);
        target.GetProperty("mayIncludeOtherSurveys").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_survey_that_names_its_stations_in_its_parents_place_is_the_models_by_its_legs()
    {
        await AllowAsync("main");
        await world.World.DbAsync(async db =>
        {
            // As a model of a project whose surveys give up their own namespace has it: every
            // station is the cave's, and only the legs say which survey they were measured in.
            var model = await InventedSqlExport.ModelAsync(
                db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, "invented");
            await InventedSqlExport.LegsAsync(db, model.Id, "invented.lower");
        });
        await PublishAsync(TwoSessions, "other");

        await RunReadingsAsync();

        (await SessionsAsync()).Select(s => s.SurveyFullName).ShouldBe(["invented.lower"]);
        (await TargetAsync()).GetProperty("leftOut").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task The_sessions_and_people_of_a_project_with_no_named_survey_are_kept_on_the_whole_project()
    {
        await AllowAsync("main");
        await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, ""));
        await PublishAsync(InventedSqlExport.Of(new InventedSqlExport.Session("", "2024-08-03", 15.5m, "Ion A.", "Maria Ionescu")));

        await RunReadingsAsync();

        var session = (await SessionsAsync()).ShouldHaveSingleItem();
        (session.SurveyFullName, session.TopoDate, session.LengthM).ShouldBe(("", new DateOnly(2024, 8, 3), 15.50m));
        (await PeopleAsync()).Select(p => p.Given).ShouldBe(["Ion", "Maria"]);
        JsonDocument.Parse((await StateAsync()).Counts).RootElement.GetProperty("leftOut").GetInt32().ShouldBe(0);
        var listed = await world.World["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{world.LinkId}/data/sessions");
        listed.GetProperty("items")[0].GetProperty("surveyPath").GetString().ShouldBe("");
    }

    [Fact]
    public async Task A_rollback_is_read_as_any_publication_is()
    {
        await AllowAsync("main");
        await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, "invented.upper", "invented.lower", "invented.third"));
        await PublishAsync(TwoSessions);
        await RunReadingsAsync();
        await PublishAsync(InventedSqlExport.Of(new InventedSqlExport.Session("third", "2024-09-01", 3m, "Ana B.")));
        await RunReadingsAsync();
        (await PeopleAsync()).Select(p => p.Given).ShouldBe(["Ana"]);

        var number = await world.AskAcceptedAsync(1, rollback: true);
        var (end, failure) = await world.RunAsync(number);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        await RunReadingsAsync();

        (await PeopleAsync()).Select(p => p.Given).Order().ShouldBe(["Ion", "Maria"]);
        (await StateAsync()).PipelinePublicationId.ShouldBe((await world.PublicationAsync(number)).Id);
    }

    [Fact]
    public async Task What_the_survey_gives_no_more_goes_when_nobody_decided_about_it_and_stays_marked_when_somebody_did()
    {
        await AllowAsync("main");
        await world.World.DbAsync(db => InventedSqlExport.ModelAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, "main", read: true, "invented.upper", "invented.lower"));
        await PublishAsync(TwoSessions);
        await RunReadingsAsync();
        await world.World.DbAsync(async db =>
        {
            var maria = await db.PipelineSurveyPeople.SingleAsync(p => p.PipelineProjectId == world.LinkId && p.Given == "Maria");
            maria.State = PipelineEvidenceState.Ignored;
            var upper = await db.PipelineSurveySessions.SingleAsync(s => s.PipelineProjectId == world.LinkId && s.SurveyFullName == "invented.upper");
            upper.State = PipelineEvidenceState.Ignored;
            await db.SaveChangesAsync();
        });

        // The next export gives the lower survey alone, surveyed by somebody else.
        await PublishAsync(InventedSqlExport.Of(new InventedSqlExport.Session("lower", "2024-08-04", 7m, "Ana B.")));
        await RunReadingsAsync();

        var people = await PeopleAsync();
        // Ion was open and is gone; Maria was decided about and stays, no longer present.
        people.Select(p => (p.Given ?? "", p.Present)).OrderBy(p => p.Item1).ToArray().ShouldBe(new[] { ("Ana", true), ("Maria", false) });
        var sessions = await SessionsAsync();
        sessions.Select(s => (s.SurveyFullName, s.Present)).OrderBy(s => s.SurveyFullName)
            .ShouldBe([("invented.lower", true), ("invented.upper", false)]);
    }

    [Fact]
    public async Task Reading_again_is_refused_when_nothing_is_published_and_when_nothing_is_allowed()
    {
        var nothing = await world.World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/read", null);
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(nothing)).ShouldBe(DataOutCodes.Data.NothingPublished);

        await PublishAsync(TwoSessions);
        var refused = await world.World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/read", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.NotAllowed);
        (await QueuedReadingsAsync()).ShouldBeEmpty();
    }

    /// <summary>The target's reading allowed, as a save of the settings or the allow route leaves it.</summary>
    private Task AllowAsync(string targetId) => world.World.DbAsync(async db =>
    {
        var state = await PipelineDataReads.StateAsync(db, world.LinkId, targetId, CancellationToken.None);
        state.AllowedAt = DateTimeOffset.UtcNow;
        state.AllowedBy = world.World["owner"].Id;
        await db.SaveChangesAsync();
    });

    /// <summary>
    /// A release of the target with its export published as data, published through the route; with
    /// <paramref name="otherTarget"/>, a release of two targets.
    /// </summary>
    private async Task PublishAsync(byte[] export, string? otherTarget = null)
    {
        var data = new MadeUpOutput("main", "db", "data", export, "main/out.sql");
        var release = otherTarget is null
            ? await world.ReleaseAsync(data)
            : await world.ReleaseAsync(data, new MadeUpOutput(otherTarget, "kml", "none", PublishingWorld.Bytes("outline"), otherTarget + "/out.kml"));
        await world.PublishAsync(release.Number);
    }

    /// <summary>The target's survey data as the link's panel is answered it.</summary>
    private async Task<JsonElement> TargetAsync() =>
        (await world.World["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{world.LinkId}/data"))
            .GetProperty("targets").EnumerateArray().Single(t => t.GetProperty("targetId").GetString() == "main");

    /// <summary>Runs every reading waiting in the queue once, as the queue would, and answers the jobs as they ended.</summary>
    private async Task<List<ProcessingJob>> RunReadingsAsync()
    {
        var ran = new List<ProcessingJob>();
        foreach (var job in await QueuedReadingsAsync())
        {
            ran.Add(await QueuedJob.RunAsync(world.Services, job.Id));
        }

        return ran;
    }

    /// <summary>The readings of this test's link waiting in the queue; the class's other tests share its database.</summary>
    private async Task<List<ProcessingJob>> QueuedReadingsAsync()
    {
        var publications = await world.World.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == world.LinkId).Select(p => p.Id).ToListAsync());
        return [.. (await QueuedJob.OfKindAsync(world.Services, ProcessingJobKinds.PipelineDataRead))
            .Where(j => j.Status == ProcessingJobStatus.Queued && publications.Contains(PipelineDataReads.Payload(j)!.PublicationId))
            .OrderBy(j => j.Id)];
    }

    private Task<PipelineDataState> StateAsync() =>
        world.World.DbAsync(db => db.PipelineDataStates.AsNoTracking().SingleAsync(s => s.PipelineProjectId == world.LinkId && s.TargetId == "main"));

    private Task<List<PipelineSurveyPerson>> PeopleAsync() =>
        world.World.DbAsync(db => db.PipelineSurveyPeople.AsNoTracking().Where(p => p.PipelineProjectId == world.LinkId).OrderBy(p => p.Given).ToListAsync());

    private Task<List<PipelineSurveySession>> SessionsAsync() =>
        world.World.DbAsync(db => db.PipelineSurveySessions.AsNoTracking().Where(s => s.PipelineProjectId == world.LinkId).OrderBy(s => s.SurveyFullName).ToListAsync());

    /// <summary>Makes the database refuse every new session row with <paramref name="sqlState"/>, as a constraint or a lost connection would.</summary>
    private Task RefuseNewSessionsAsync(string sqlState) => world.World.DbAsync(db => db.Database.ExecuteSqlRawAsync(sqlState switch
    {
        // A failure in passing: the database says "try again".
        "40001" => """
            create or replace function test_refuse_session() returns trigger language plpgsql as $$
            begin raise exception 'refused by the test' using errcode = '40001'; end $$;
            create trigger test_refuse_session before insert on pipeline_survey_sessions
                for each row execute function test_refuse_session();
            """,
        _ => """
            create or replace function test_refuse_session() returns trigger language plpgsql as $$
            begin raise exception 'refused by the test' using errcode = 'P0001'; end $$;
            create trigger test_refuse_session before insert on pipeline_survey_sessions
                for each row execute function test_refuse_session();
            """,
    }));

    private Task AcceptNewSessionsAsync() => world.World.DbAsync(db => db.Database.ExecuteSqlRawAsync("""
        drop trigger if exists test_refuse_session on pipeline_survey_sessions;
        drop function if exists test_refuse_session();
        """));
}
