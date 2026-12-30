// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Api.Tests;

/// <summary>
/// The scans a linked repository's surveys are measured against, as names: written by whoever may
/// push and by whoever may change the settings, counted only when they are scans of the caves the
/// link covers, and told only to who sees those caves' survey models.
/// </summary>
/// <remarks>The scans are rows nothing opens, the repositories are made on disk; every cave, file and account is invented.</remarks>
public sealed class PipelineScanTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string File = """
        version: 1
        kind: therion-project
        inputs:
          thconfig: thconfig

        """;

    private PublishingWorld world = null!;

    private PipelineRightsWorld World => world.World;

    private Guid OwnerId => World["owner"].Id;

    private HttpClient Owner => World["owner"].Client;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    // ---- the file's names ----

    [Fact]
    public async Task A_build_writes_what_its_file_names_over_what_the_last_one_named_and_leaves_what_people_named()
    {
        var (repository, linkId, caveId) = await LinkedAsync();
        var first = await ScanAsync(caveId);
        var second = await ScanAsync(caveId);
        repository.Commit((PipelineDefinition.FileName, File + Named(("old", first, 0.5), ("low", second, null))));
        await BuildAsync(linkId);

        (await RowsAsync(linkId)).Select(r => (r.Name, r.CaveSurveyId, r.TargetId, r.WarnOver, r.FromFile, r.LinkedBy)).ShouldBe(
            [("low", second, "main", null, true, null), ("old", first, "main", 0.5, true, null)], ignoreOrder: true);

        // A person names a third one; the next commit drops one of the file's and changes the other.
        var third = await ScanAsync(caveId);
        await AcceptedAsync(await AddAsync(linkId, "by-hand", third));
        repository.Commit((PipelineDefinition.FileName, File + Named(("old", second, 1.5))));
        await BuildAsync(linkId);
        (await RowsAsync(linkId)).Select(r => (r.Name, r.CaveSurveyId, r.WarnOver, r.FromFile)).ShouldBe(
            [("old", second, 1.5, true), ("by-hand", third, null, false)], ignoreOrder: true);

        // A file that names none takes its own back, and only those.
        repository.Commit((PipelineDefinition.FileName, File));
        await BuildAsync(linkId);
        (await RowsAsync(linkId)).ShouldHaveSingleItem().Name.ShouldBe("by-hand");
    }

    [Fact]
    public async Task A_file_without_scans_plans_keys_and_follows_up_as_one_that_names_them_does_and_nothing_is_queued_for_it()
    {
        var (repository, linkId, caveId) = await LinkedAsync();
        repository.Commit((PipelineDefinition.FileName, File));
        var bare = await BuildAsync(linkId);
        await FollowUpAsync(bare.ReleaseId!.Value);
        (await RowsAsync(linkId)).ShouldBeEmpty();
        (await ComparisonsAsync(linkId)).ShouldBeEmpty();

        // The same with a scan named: the steps, their keys and the definition's hash are what they were.
        repository.Commit((PipelineDefinition.FileName, File + Named(("old", await ScanAsync(caveId), 0.5))));
        var naming = await BuildAsync(linkId);
        naming.DefinitionHash.ShouldBe(bare.DefinitionHash);
        Steps(naming).ShouldBe(Steps(bare));
        (await KeysAsync(naming.Id)).ShouldBe(await KeysAsync(bare.Id));
    }

    [Fact]
    public async Task A_trial_of_a_build_writes_no_scans()
    {
        await using var trials = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, compiler: new FakeSurveyCompiler { MapsFitFrom = 2000 });
        var caveId = await trials.CreateCaveAsync();
        var repository = trials.Repository();
        repository.Commit((PipelineDefinition.FileName, File + "  scale: 500\n" + Named(("old", Guid.CreateVersion7(), null))));
        var linkId = (await trials.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var first = await trials.BuildAsync(linkId);
        await trials.RunBuildAsync(first);
        (await trials.DbAsync(db => db.PipelineProjectScans.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(1);

        // What an ordinary build would write again, the trial leaves as it is.
        await trials.DbAsync(db => db.PipelineProjectScans.Where(s => s.PipelineProjectId == linkId).ExecuteDeleteAsync());
        var asked = await trials["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 2000 });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var trial = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await trials.RunBuildAsync(trial);
        (await trials.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == trial))).Status.ShouldBe(PipelineStatus.Succeeded);
        (await trials.DbAsync(db => db.PipelineProjectScans.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);
    }

    // ---- who is told of a scan ----

    [Fact]
    public async Task A_name_that_means_no_scan_here_is_told_one_way_whatever_it_is()
    {
        var elsewhere = await World.CreateCaveAsync();
        var ofAnotherCave = await ScanAsync(elsewhere);
        var unfinished = (await World.DbAsync(db => ScanRows.AddAsync(db, world.CaveId, OwnerId, tiled: false))).SurveyId;
        var deleted = await ScanAsync(world.CaveId);
        await World.DbAsync(db => db.CaveSurveys.Where(s => s.Id == deleted).ExecuteDeleteAsync());
        var lineplot = await World.DbAsync(async db =>
        {
            var survey = new CaveSurvey { CaveFeatureId = world.CaveId, Title = "Invented survey", Source = SurveyOrigin.Therion };
            db.CaveSurveys.Add(survey);
            await db.SaveChangesAsync();
            return survey.Id;
        });
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        var real = await ScanAsync(world.CaveId);
        Guid[] wrong = [ofAnotherCave, unfinished, deleted, lineplot, Guid.CreateVersion7()];
        await NameAsync(world.LinkId, [.. wrong.Select((id, i) => ($"scan-{i}", id)), ("scan-real", real)]);

        // The owner of every cave here, who has them all: the link's page tells no more than anybody's.
        var listed = (await Owner.GetFromJsonAsync<JsonElement>(Scans(world.LinkId))).GetProperty("named").EnumerateArray().ToList();
        listed.Count.ShouldBe(wrong.Length + 1);
        listed.Where(l => l.GetProperty("name").GetString() != "scan-real").Select(l => WithoutName(l, "id")).Distinct().ShouldHaveSingleItem()
            .ShouldContain("scan=;");
        listed.Single(l => l.GetProperty("name").GetString() == "scan-real").GetProperty("scan").GetProperty("caveSurveyId").GetGuid().ShouldBe(real);

        var lines = (await Owner.GetFromJsonAsync<JsonElement>(OfRelease(world.LinkId, release.Number))).EnumerateArray().ToList();
        lines.Count.ShouldBe(wrong.Length + 1);
        lines.Where(l => l.GetProperty("name").GetString() != "scan-real").Select(l => WithoutName(l)).Distinct().ShouldHaveSingleItem()
            .ShouldContain("mayCompare=False");

        // None of them is measured; the real one is, once.
        await FollowUpAsync(release.Id);
        (await ComparisonsAsync(world.LinkId)).ShouldHaveSingleItem().TargetId.ShouldBe("main");
    }

    [Fact]
    public async Task Naming_a_scan_of_another_cave_opens_nothing_and_asks_nothing_of_it()
    {
        // The cave is its owner's alone, and the file of somebody else's repository names its scan.
        await World.AddAsync("keeper", GlobalRoles.Editor);
        var hidden = await World.CreateCaveAsync(by: "keeper", visibility: "private", inClub: false, locationProtected: true);
        var (survey, model) = await World.DbAsync(db => ScanRows.AddAsync(db, hidden, World["keeper"].Id, "Kept quiet"));
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        await NameAsync(world.LinkId, ("old", survey));

        var told = await Owner.GetStringAsync(Scans(world.LinkId)) + await Owner.GetStringAsync(OfRelease(world.LinkId, release.Number));
        told.ShouldNotContain("Kept quiet");
        told.ShouldNotContain(hidden.ToString());
        told.ShouldNotContain(model.ToString());

        // Asked for by its version's id, added by its own id: as an id nobody ever had.
        await SameRefusalAsync(
            () => Owner.PostAsync(Compare(world.LinkId, release.Number, model), null),
            () => Owner.PostAsync(Compare(world.LinkId, release.Number, Guid.CreateVersion7()), null));
        await WithTargetsAsync(world.LinkId, "main");
        await SameRefusalAsync(() => AddAsync(world.LinkId, "new", survey), () => AddAsync(world.LinkId, "new", Guid.CreateVersion7()));

        await FollowUpAsync(release.Id);
        (await ComparisonsAsync(world.LinkId)).ShouldBeEmpty();
        (await World.DbAsync(db => db.ScanComparisons.CountAsync(c => c.CaveFeatureId == hidden))).ShouldBe(0);
    }

    [Fact]
    public async Task The_figures_are_given_with_the_exact_place_of_the_cave_and_to_nobody_without_it()
    {
        var caveId = await World.CreateCaveAsync(locationProtected: true, visibility: "private", inClub: false);
        var linkId = (await World.LinkAsync(caveId, World.Repository().Url)).GetProperty("id").GetGuid();
        var (survey, model) = await World.DbAsync(db => ScanRows.AddAsync(db, caveId, OwnerId, "Quiet scan"));
        await NameAsync(linkId, ("old", survey));
        var release = await World.DbAsync(db => PublishingTestData.ReleaseAsync(
            db, world.Services.GetRequiredService<SilexGis.Infrastructure.Pipelines.Store.PipelineArtefactStore>(), linkId,
            [new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas"))], [caveId]));
        await FiguresAsync(release.Id, caveId, model, nineOfTen: 1.25);
        foreach (var name in new[] { "placer", "reader", "stranger" })
        {
            await World.AddAsync(name, GlobalRoles.Viewer);
        }

        await World.GrantOnCaveAsync(caveId, (World["placer"].Id, "read, viewExactLocation", "allow"), (World["reader"].Id, "read", "allow"));
        await World.GrantOnLinkAsync(linkId, (World["placer"].Id, "read"), (World["reader"].Id, "read"), (World["stranger"].Id, "read"));

        var line = (await World["placer"].Client.GetFromJsonAsync<JsonElement>(OfRelease(linkId, release.Number))).EnumerateArray().ShouldHaveSingleItem();
        line.GetProperty("figures").GetProperty("worstStation").GetString().ShouldBe("made.up.7");
        line.GetProperty("mayCompare").GetBoolean().ShouldBeFalse();
        (await World["placer"].Client.PostAsync(Compare(linkId, release.Number, model), null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var named = await World["placer"].Client.GetFromJsonAsync<JsonElement>(Scans(linkId));
        named.GetProperty("named").EnumerateArray().ShouldHaveSingleItem().GetProperty("scan").GetProperty("title").GetString().ShouldBe("Quiet scan");
        named.GetProperty("mayEdit").GetBoolean().ShouldBeFalse();
        named.GetProperty("available").GetArrayLength().ShouldBe(0, "what could be added is for who may add");

        // Who sees the cave without its place, and who sees nothing of it, are told there is nothing there.
        foreach (var name in new[] { "reader", "stranger" })
        {
            var client = World[name].Client;
            foreach (var response in new[]
            {
                await client.GetAsync(Scans(linkId)),
                await client.GetAsync(OfRelease(linkId, release.Number)),
                await client.PostAsync(Compare(linkId, release.Number, model), null),
                await AddAsync(linkId, "new", survey, client: client),
            })
            {
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await response.Content.ReadAsStringAsync()).ShouldNotContain("Quiet scan");
            }
        }

        // The place is taken back, and the figures with it.
        await World.GrantOnCaveAsync(caveId, (World["placer"].Id, "read", "allow"));
        (await World["placer"].Client.GetAsync(OfRelease(linkId, release.Number))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>What a person typed may say what the scan is of; the file's names are read in the file.</summary>
    [Fact]
    public async Task The_name_a_person_gave_a_scan_goes_with_the_scan_or_with_the_right_to_change_it()
    {
        var gone = await World.CreateCaveAsync();
        var (scan, _) = await World.DbAsync(db => ScanRows.AddAsync(db, gone, OwnerId));
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        await NameAsync(world.LinkId, fromFile: false, "main", ("the-telling-name", scan), ("seen", await ScanAsync(world.CaveId)));
        await NameAsync(world.LinkId, ("in-file", Guid.CreateVersion7()));
        await World.AddAsync("viewer", GlobalRoles.Viewer);
        await World.GrantOnLinkAsync(world.LinkId, (World["viewer"].Id, "read"));

        foreach (var url in new[] { Scans(world.LinkId), OfRelease(world.LinkId, release.Number) })
        {
            async Task<List<string?>> NamesAsync(HttpClient client)
            {
                var answer = await client.GetFromJsonAsync<JsonElement>(url);
                return [.. (answer.ValueKind == JsonValueKind.Array ? answer : answer.GetProperty("named")).EnumerateArray()
                    .Select(l => l.GetProperty("name").GetString())];
            }

            (await NamesAsync(World["viewer"].Client)).ShouldBe(["in-file", "seen", null], url);
            (await NamesAsync(Owner)).ShouldBe(["in-file", "seen", "the-telling-name"], url);
        }
    }

    [Fact]
    public async Task Every_route_asks_for_a_session()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        var anonymous = World.Anonymous;
        foreach (var response in new[]
        {
            await anonymous.GetAsync(Scans(world.LinkId)),
            await AddAsync(world.LinkId, "new", Guid.CreateVersion7(), client: anonymous),
            await anonymous.DeleteAsync($"{Scans(world.LinkId)}/{Guid.CreateVersion7()}"),
            await anonymous.GetAsync(OfRelease(world.LinkId, release.Number)),
            await anonymous.PostAsync(Compare(world.LinkId, release.Number, Guid.CreateVersion7()), null),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task A_scan_of_a_cave_a_target_is_bound_to_counts_as_long_as_it_is_bound()
    {
        var other = await World.CreateCaveAsync();
        var (survey, model) = await World.DbAsync(db => ScanRows.AddAsync(db, other, OwnerId));
        var release = await world.ReleaseAsync(new MadeUpOutput("lower", "atlas", "document", PublishingWorld.Bytes("atlas")));
        await NameAsync(world.LinkId, "lower", ("old", survey));
        await World.DbAsync(db => PublishingTestData.BindAsync(db, world.LinkId, "lower", other, OwnerId));
        await FiguresAsync(release.Id, other, model, nineOfTen: 0.25, target: "lower");
        (await LineAsync(release)).GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Object);

        await World.DbAsync(db => db.PipelineProjectTargets.Where(t => t.PipelineProjectId == world.LinkId).ExecuteDeleteAsync());
        var line = await LineAsync(release);
        line.GetProperty("scan").ValueKind.ShouldBe(JsonValueKind.Null);
        line.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);
        line.GetProperty("status").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_warning_is_the_named_distance_held_against_nine_of_ten_stations_now()
    {
        var (survey, model) = await World.DbAsync(db => ScanRows.AddAsync(db, world.CaveId, OwnerId));
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        await NameAsync(world.LinkId, ("old", survey));
        await FiguresAsync(release.Id, world.CaveId, model, nineOfTen: 1.25);

        // No limit, a limit it is on, one it is over; and too few stations to say anything of a share.
        foreach (var (warnOver, warned) in new (double?, bool)[] { (null, false), (1.25, false), (1.2, true) })
        {
            await World.DbAsync(db => db.PipelineProjectScans.Where(s => s.PipelineProjectId == world.LinkId)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.WarnOver, warnOver)));
            (await LineAsync(release)).GetProperty("warned").GetBoolean().ShouldBe(warned, $"warn over {warnOver}");
        }

        await FiguresAsync(release.Id, world.CaveId, model, nineOfTen: null);
        (await LineAsync(release)).GetProperty("warned").GetBoolean().ShouldBeFalse();

        // It is no matter of the cave's own comparisons.
        (await Owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-models/{model}/comparisons")).GetArrayLength().ShouldBe(0);
    }

    // ---- it never stops anything ----

    [Fact]
    public async Task A_warned_release_is_published_without_a_word_about_its_scan()
    {
        var (survey, model) = await World.DbAsync(db => ScanRows.AddAsync(db, world.CaveId, OwnerId));
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        var plan = await PlanAsync(release);
        await NameAsync(world.LinkId, ("old", survey));
        await World.DbAsync(db => db.PipelineProjectScans.Where(s => s.PipelineProjectId == world.LinkId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.WarnOver, 0.05)));
        await FiguresAsync(release.Id, world.CaveId, model, nineOfTen: 4.5);
        (await LineAsync(release)).GetProperty("warned").GetBoolean().ShouldBeTrue();

        (await PlanAsync(release)).ShouldBe(plan, "what is asked before publishing is what it was");
        await world.PublishAsync(release.Number);
        (await world.LiveAsync())["main"].ShouldBe(release.Number);
    }

    [Fact]
    public async Task A_scan_that_cannot_be_measured_against_keeps_no_release_from_being_published_by_itself()
    {
        await using var broken = await PublishingWorld.CreateAsync(
            postgres.ConnectionString,
            services =>
            {
                services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true);
                services.ConfigureDbContext<SilexGisDbContext>(o => o.AddInterceptors(new NoComparisons()));
            });
        var owner = broken.World["owner"].Id;
        var (survey, _) = await broken.World.DbAsync(db => ScanRows.AddAsync(db, broken.CaveId, owner));
        await broken.World.DbAsync(async db =>
        {
            db.PipelineProjectScans.Add(new PipelineProjectScan
            {
                PipelineProjectId = broken.LinkId, Name = "old", CaveSurveyId = survey, TargetId = "main", FromFile = true,
            });
            await db.SaveChangesAsync();
        });
        await broken.PublishAsync((await broken.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")))).Number);
        await broken.SetModeOkAsync("everyBuild");
        var next = await broken.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await broken.UpdateLinkAsync(p => p.LastSeenCommit = next.CommitSha);

        // The follow-up as its job runs it: it ends well, and what it decided stands.
        await FollowUpAsync(next.Id, broken);
        var publication = (await broken.AutomaticPublicationsAsync()).ShouldHaveSingleItem();
        (await broken.RunAsync(publication.Number)).End.ShouldBe(PublishRunEnd.Succeeded);
        (await broken.LiveAsync())["main"].ShouldBe(next.Number);
        (await broken.World.DbAsync(db => db.ScanComparisons.CountAsync(c => c.PipelineReleaseId == next.Id))).ShouldBe(0);
    }

    /// <summary>What a build's file names is read and written inside what ends a build that cannot be planned.</summary>
    [Fact]
    public async Task A_build_whose_scans_cannot_be_kept_ends_as_one_that_could_not_be_planned()
    {
        var (repository, linkId, _) = await LinkedAsync();
        repository.Commit((PipelineDefinition.FileName, File + Named(("old", Guid.CreateVersion7(), 0.5))));
        var runId = await World.BuildAsync(linkId);
        await World.DbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE pipeline_project_scans RENAME TO pipeline_project_scans_away"));
        try
        {
            await World.RunBuildAsync(runId);
        }
        finally
        {
            await World.DbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE pipeline_project_scans_away RENAME TO pipeline_project_scans"));
        }

        var run = await World.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        run.FinishedAt.ShouldNotBeNull();
    }

    /// <summary>Somebody asks for one of them between the look and the save.</summary>
    [Fact]
    public async Task Of_several_scans_one_that_somebody_asks_for_meanwhile_does_not_keep_the_others_from_being_measured()
    {
        var race = new AskedMeanwhile();
        await using var busy = await PublishingWorld.CreateAsync(
            postgres.ConnectionString, services => services.ConfigureDbContext<SilexGisDbContext>(o => o.AddInterceptors(race)));
        var owner = busy.World["owner"].Id;
        var release = await busy.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")));
        var scans = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var (survey, model) = await busy.World.DbAsync(db => ScanRows.AddAsync(db, busy.CaveId, owner));
            scans.Add(model);
            await busy.World.DbAsync(async db =>
            {
                db.PipelineProjectScans.Add(new PipelineProjectScan
                {
                    PipelineProjectId = busy.LinkId, Name = $"scan-{i}", CaveSurveyId = survey, TargetId = "main", FromFile = true,
                });
                await db.SaveChangesAsync();
            });
        }

        race.Asked = new ScanComparisonRow
        {
            CaveFeatureId = busy.CaveId, ScanModelId = scans[1], PipelineReleaseId = release.Id, TargetId = "main", RequestedBy = owner,
        };
        race.Elsewhere = busy.Services;
        await FollowUpAsync(release.Id, busy);

        var rows = await busy.World.DbAsync(db => db.ScanComparisons.AsNoTracking().Where(c => c.PipelineReleaseId == release.Id).ToListAsync());
        rows.Select(r => r.ScanModelId).ShouldBe(scans, ignoreOrder: true);
        rows.Where(r => r.RequestedBy == null).Select(r => r.ScanModelId).ShouldBe([scans[0], scans[2]], ignoreOrder: true);
        var ids = rows.ConvertAll(r => r.Id.ToString());
        (await busy.World.DbAsync(db => db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.ReleaseScanComparison).ToListAsync()))
            .Count(j => ids.Exists(id => j.Payload.Contains(id, StringComparison.Ordinal))).ShouldBe(2);
    }

    /// <summary>Has one comparison asked for just before the first save of others.</summary>
    private sealed class AskedMeanwhile : SaveChangesInterceptor
    {
        public ScanComparisonRow? Asked { get; set; }

        public IServiceProvider? Elsewhere { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Asked is { } row && eventData.Context!.ChangeTracker.Entries<ScanComparisonRow>().Any())
            {
                Asked = null;
                await using var scope = Elsewhere!.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                db.ScanComparisons.Add(row);
                await db.SaveChangesAsync(cancellationToken);
            }

            return result;
        }
    }

    /// <summary>A database that takes no comparison of a scan.</summary>
    private sealed class NoComparisons : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<ScanComparisonRow>().Any()
                ? throw new InvalidOperationException("no comparison is taken here")
                : ValueTask.FromResult(result);
    }

    // ---- naming one on the page ----

    [Fact]
    public async Task Who_may_change_the_settings_names_a_scan_and_takes_it_off_and_both_are_kept_in_the_history()
    {
        var survey = await ScanAsync(world.CaveId);
        await WithTargetsAsync(world.LinkId, "main");
        var before = await Owner.GetFromJsonAsync<JsonElement>(Scans(world.LinkId));
        before.GetProperty("mayEdit").GetBoolean().ShouldBeTrue();
        before.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["main"]);
        before.GetProperty("available").EnumerateArray().ShouldHaveSingleItem().GetProperty("caveSurveyId").GetGuid().ShouldBe(survey);

        var added = await AcceptedAsync(await AddAsync(world.LinkId, "old", survey, warnOver: 0.5));
        var row = added.GetProperty("named").EnumerateArray().ShouldHaveSingleItem();
        row.GetProperty("fromFile").GetBoolean().ShouldBeFalse();
        row.GetProperty("warnOver").GetDouble().ShouldBe(0.5);
        row.GetProperty("scan").GetProperty("caveSurveyId").GetGuid().ShouldBe(survey);
        (await RowsAsync(world.LinkId)).ShouldHaveSingleItem().LinkedBy.ShouldBe(OwnerId);

        var removed = await Owner.DeleteAsync($"{Scans(world.LinkId)}/{row.GetProperty("id").GetGuid()}");
        (await AcceptedAsync(removed)).GetProperty("named").GetArrayLength().ShouldBe(0);
        await RefusedAsync(
            await Owner.DeleteAsync($"{Scans(world.LinkId)}/{row.GetProperty("id").GetGuid()}"), HttpStatusCode.NotFound, "pipeline_scan.not_found");

        var history = (await World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == world.LinkId.ToString()).OrderBy(a => a.Id).ToListAsync()))
            .Where(a => a.Changes?.Contains("comparedScan", StringComparison.Ordinal) == true).ToList();
        history.Select(a => a.UserId).ShouldBe([OwnerId, OwnerId]);
        var changes = history.Select(a => JsonDocument.Parse(a.Changes!).RootElement.GetProperty("comparedScan")).ToList();
        changes[0].GetProperty("old").ValueKind.ShouldBe(JsonValueKind.Null);
        changes[0].GetProperty("new").GetProperty("scan").GetString().ShouldBe(survey.ToString());
        changes[1].GetProperty("old").GetProperty("name").GetString().ShouldBe("old");
        changes[1].GetProperty("new").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Naming_a_scan_asks_edit_and_reading_the_names_does_not()
    {
        var survey = await ScanAsync(world.CaveId);
        await WithTargetsAsync(world.LinkId, "main");
        await NameAsync(world.LinkId, fromFile: false, "main", ("old", survey));
        await World.AddAsync("viewer", GlobalRoles.Viewer);
        await World.GrantOnLinkAsync(world.LinkId, (World["viewer"].Id, "read"));
        var viewer = World["viewer"].Client;

        var listed = await viewer.GetFromJsonAsync<JsonElement>(Scans(world.LinkId));
        listed.GetProperty("mayEdit").GetBoolean().ShouldBeFalse();
        listed.GetProperty("targets").GetArrayLength().ShouldBe(0);
        listed.GetProperty("mostWarnOver").GetDouble().ShouldBe(ScanComparison.ReachM);
        (await AddAsync(world.LinkId, "new", survey, client: viewer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var row = (await RowsAsync(world.LinkId)).ShouldHaveSingleItem();
        (await viewer.DeleteAsync($"{Scans(world.LinkId)}/{row.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await RowsAsync(world.LinkId)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task What_cannot_be_named_is_refused_with_its_reason()
    {
        var survey = await ScanAsync(world.CaveId);

        // Before a build nobody knows what the targets are.
        await RefusedAsync(await AddAsync(world.LinkId, "old", survey), HttpStatusCode.Conflict, "pipeline_scan.target_unknown");
        await WithTargetsAsync(world.LinkId, "main", "second");
        await RefusedAsync(await AddAsync(world.LinkId, "old", survey, target: "third"), HttpStatusCode.Conflict, "pipeline_scan.target_unknown");

        foreach (var response in new[]
        {
            await AddAsync(world.LinkId, "Not A Name", survey),
            await AddAsync(world.LinkId, null, survey),
            await AddAsync(world.LinkId, "old", Guid.Empty),
            await AddAsync(world.LinkId, "old", survey, target: ""),
            await AddAsync(world.LinkId, "old", survey, warnOver: 0),
            await AddAsync(world.LinkId, "old", survey, warnOver: 5.1),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        }

        // Named by the file already: not twice, and not taken off here.
        await NameAsync(world.LinkId, ("in-file", survey));
        await RefusedAsync(await AddAsync(world.LinkId, "old", survey), HttpStatusCode.Conflict, "pipeline_scan.named_already");
        await RefusedAsync(await AddAsync(world.LinkId, "in-file", survey, target: "second"), HttpStatusCode.Conflict, "pipeline_scan.name_taken");
        var filed = (await RowsAsync(world.LinkId)).ShouldHaveSingleItem();
        await RefusedAsync(await Owner.DeleteAsync($"{Scans(world.LinkId)}/{filed.Id}"), HttpStatusCode.Conflict, "pipeline_scan.from_file");

        for (var i = 0; i < ProjectScans.MaxLinked; i++)
        {
            await AcceptedAsync(await AddAsync(world.LinkId, $"scan-{i}", await ScanAsync(world.CaveId)));
        }

        await RefusedAsync(
            await AddAsync(world.LinkId, "one-more", await ScanAsync(world.CaveId)), HttpStatusCode.Conflict, "pipeline_scan.too_many");
        (await RowsAsync(world.LinkId)).Count.ShouldBe(ProjectScans.MaxLinked + 1);
    }

    [Fact]
    public async Task What_the_file_says_of_a_scan_counts_over_what_a_person_said_of_it()
    {
        var survey = await ScanAsync(world.CaveId);
        await NameAsync(world.LinkId, fromFile: false, "main", ("by-hand", survey));
        await NameAsync(world.LinkId, ("in-file", survey));
        (await Owner.GetFromJsonAsync<JsonElement>(Scans(world.LinkId))).GetProperty("named").EnumerateArray()
            .Select(n => n.GetProperty("name").GetString()).ShouldBe(["in-file"]);
    }

    // ---- helpers ----

    private static string Scans(Guid linkId) => $"/api/v1/pipeline-projects/{linkId}/scans";

    private static string OfRelease(Guid linkId, int number) => $"/api/v1/pipeline-projects/{linkId}/releases/{number}/scans";

    private static string Compare(Guid linkId, int number, Guid model, string target = "main") =>
        $"{OfRelease(linkId, number)}/{model}/comparison?target={target}";

    private static string Named(params (string Name, Guid Scan, double? WarnOver)[] scans) => "scans:\n" + string.Concat(scans.Select(s =>
        $"  - id: {s.Name}\n    scan: {s.Scan}\n" + (s.WarnOver is { } most ? FormattableString.Invariant($"    warn-over: {most}\n") : string.Empty)));

    private async Task<(TestGitRepository Repository, Guid LinkId, Guid CaveId)> LinkedAsync()
    {
        var caveId = await World.CreateCaveAsync();
        var repository = World.Repository();
        return (repository, (await World.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid(), caveId);
    }

    private async Task<PipelineRun> BuildAsync(Guid linkId)
    {
        var runId = await World.BuildAsync(linkId);
        await World.RunBuildAsync(runId);
        var run = await World.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode + " " + run.Problems);
        return run;
    }

    private static List<string> Steps(PipelineRun run) =>
        [.. RunPlan.Parse(run.Plan!)!.Steps.Select(s => JsonSerializer.Serialize(s, JsonSerializerOptions.Web).Replace(run.CommitSha!, "commit", StringComparison.Ordinal))];

    /// <summary>What each step's result is kept under, all but the fetch's, which is the commit's.</summary>
    private Task<List<string>> KeysAsync(Guid runId) => World.DbAsync(async db =>
        (await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId && s.StepId.StartsWith("compile")).OrderBy(s => s.StepId).ToListAsync())
            .ConvertAll(s => $"{s.StepId} {s.ReuseKey}"));

    private async Task<Guid> ScanAsync(Guid caveId) => (await World.DbAsync(db => ScanRows.AddAsync(db, caveId, OwnerId))).SurveyId;

    /// <summary>Names scans as a build of a file would, without one.</summary>
    private Task NameAsync(Guid linkId, params (string Name, Guid Survey)[] scans) => NameAsync(linkId, fromFile: true, "main", scans);

    private Task NameAsync(Guid linkId, string target, params (string Name, Guid Survey)[] scans) => NameAsync(linkId, fromFile: true, target, scans);

    private Task NameAsync(Guid linkId, bool fromFile, string target, params (string Name, Guid Survey)[] scans) => World.DbAsync(async db =>
    {
        db.PipelineProjectScans.AddRange(scans.Select(s => new PipelineProjectScan
        {
            PipelineProjectId = linkId,
            Name = s.Name,
            CaveSurveyId = s.Survey,
            TargetId = target,
            FromFile = fromFile,
        }));
        await db.SaveChangesAsync();
    });

    /// <summary>Has the link's stored settings name these targets, as a build's plan does otherwise.</summary>
    private Task WithTargetsAsync(Guid linkId, params string[] targets) => World.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Definition, JsonSerializer.Serialize(new
        {
            version = 1,
            kind = "therion-project",
            targets = targets.Select(t => new { id = t, thconfig = "thconfig", outputs = new[] { "3d" } }),
        }, JsonSerializerOptions.Web))));

    /// <summary>Figures of a release beside a scan, as a comparison leaves them.</summary>
    private Task FiguresAsync(Guid releaseId, Guid caveId, Guid model, double? nineOfTen, string target = "main") => World.DbAsync(async db =>
    {
        await db.ScanComparisons.Where(c => c.PipelineReleaseId == releaseId).ExecuteDeleteAsync();
        db.ScanComparisons.Add(new ScanComparisonRow
        {
            CaveFeatureId = caveId,
            ScanModelId = model,
            PipelineReleaseId = releaseId,
            TargetId = target,
            Status = ScanComparisonStatus.Done,
            Figures = JsonSerializer.Serialize(
                new ScanComparisonFigures { CellM = 0.1, Stations = 40, Covered = 31, NineOfTenM = nineOfTen, WorstM = 2.5, WorstStation = "made.up.7", Legs = 39 },
                JsonSerializerOptions.Web),
            FinishedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    });

    private async Task<JsonElement> LineAsync(PipelineRelease release) =>
        (await Owner.GetFromJsonAsync<JsonElement>(OfRelease(release.PipelineProjectId, release.Number))).EnumerateArray().ShouldHaveSingleItem();

    /// <summary>What publishing the release would do, as the screen that asks for it reads it.</summary>
    private async Task<string> PlanAsync(PipelineRelease release)
    {
        var response = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/releases/{release.Number}/publish-preview");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadAsStringAsync();
    }

    private async Task FollowUpAsync(Guid releaseId, PublishingWorld? of = null)
    {
        await using var scope = (of ?? world).Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineReleaseFollowUp);
        await handler.ExecuteAsync(
            new ProcessingJob
            {
                Kind = ProcessingJobKinds.PipelineReleaseFollowUp,
                Payload = JsonSerializer.Serialize(new { releaseId }, JsonSerializerOptions.Web),
            },
            CancellationToken.None);
    }

    private Task<List<ScanComparisonRow>> ComparisonsAsync(Guid linkId) => World.DbAsync(db => db.ScanComparisons.AsNoTracking()
        .Where(c => db.PipelineReleases.Any(r => r.Id == c.PipelineReleaseId && r.PipelineProjectId == linkId)).ToListAsync());

    private Task<List<PipelineProjectScan>> RowsAsync(Guid linkId) =>
        World.DbAsync(db => db.PipelineProjectScans.AsNoTracking().Where(s => s.PipelineProjectId == linkId).ToListAsync());

    private Task<HttpResponseMessage> AddAsync(
        Guid linkId, string? name, Guid survey, string target = "main", double? warnOver = null, HttpClient? client = null) =>
        (client ?? Owner).PostAsJsonAsync(Scans(linkId), new { name, caveSurveyId = survey, targetId = target, warnOver });

    private static async Task<JsonElement> AcceptedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(code);
    }

    /// <summary>Two requests refused with nothing to tell them apart but the address asked and the request's own number.</summary>
    private static async Task SameRefusalAsync(Func<Task<HttpResponseMessage>> one, Func<Task<HttpResponseMessage>> other)
    {
        var said = new List<string>();
        foreach (var ask in new[] { one, other })
        {
            var response = await ask();
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            said.Add(WithoutName(await response.Content.ReadFromJsonAsync<JsonElement>(), "traceId", "instance", "requestId"));
        }

        said[0].ShouldBe(said[1]);
        said[0].ShouldContain("pipeline_scan.not_found");
    }

    /// <summary>What an answer says, all but its name and the members left out.</summary>
    private static string WithoutName(JsonElement answer, params string[] besides) => string.Concat(answer.EnumerateObject()
        .Where(p => p.Name != "name" && !besides.Contains(p.Name))
        .Select(p => $"{p.Name}={p.Value};"));
}
