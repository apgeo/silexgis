// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// A build whose map was too large for its page, tried again at a smaller scale: the trial is a
/// build of the same commit marked with its scale, keeps its files, makes no version of the survey
/// and changes neither the repository nor the link; taking its scale changes the link's settings,
/// and the next build reuses the trial's compile. Where the repository's own files give the scale,
/// the file and line to change are named instead.
/// </summary>
/// <remarks>
/// Every repository is an invented Therion project; the stand-in compiler measures an invented
/// survey three kilometres long and draws its maps only from 1:2000, as Therion does for a cave too
/// long for its page.
/// </remarks>
public sealed class PipelineTrialBuildTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const int FitsFrom = 2000;

    private const string InventedStatistics = """
        ##### cavern log file #####
          1> Survey contains 42 survey stations, joined by 57 shots.
          2> Total length of survey shots = 3312.40m ( 3311.95m adjusted)
          3> Vertical range = 61.20m (from 1.17@inventata at 1234.50m to 1.23@inventata at 1173.30m)
          4> North-South range = 1200.00m (from 1.4@inventata at 5041203.00m to 1.9@inventata at 5040003.00m)
          5> East-West range = 3000.00m (from 1.11@inventata at 415264.50m to 1.2@inventata at 412264.50m)
        ##### end of cavern log file #####
        """;

    private readonly FakeSurveyCompiler compiler = new() { MapsFitFrom = FitsFrom, StatisticsBlock = InventedStatistics };
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(
        postgres.ConnectionString,
        compiler: compiler);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_trial_at_a_smaller_scale_draws_the_map_makes_no_version_and_its_scale_taken_is_reused_by_the_next_build()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document(scale: 500));
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);

        var built = await RunAsync(first);
        built.GetProperty("trialScale").ValueKind.ShouldBe(JsonValueKind.Null);
        built.GetProperty("canTryScale").GetBoolean().ShouldBeTrue();
        var tooLarge = built.GetProperty("mapTooLarge");
        tooLarge.GetProperty("drawnAt").GetInt32().ShouldBe(500);
        Proposals(tooLarge).ShouldBe([1000, 2000, 2500]);
        var releases = await ReleasesAsync(linkId);
        var definition = await DefinitionAsync(linkId);

        // The first offer is still too large for the page: the trial says so and offers the next.
        var tooSmall = await TryAsync(first, 1000);
        await world.RunBuildAsync(tooSmall);
        var stillTooLarge = await RunAsync(tooSmall);
        stillTooLarge.GetProperty("status").GetString().ShouldBe("succeeded");
        stillTooLarge.GetProperty("trialScale").GetInt32().ShouldBe(1000);
        Proposals(stillTooLarge.GetProperty("mapTooLarge")).ShouldBe([2000, 2500, 5000]);
        stillTooLarge.GetProperty("canUseScale").GetBoolean().ShouldBeFalse();

        var trial = await TryAsync(tooSmall, FitsFrom);
        await world.RunBuildAsync(trial);
        var drawn = await RunAsync(trial);
        drawn.GetProperty("status").GetString().ShouldBe("succeeded");
        drawn.GetProperty("trialScale").GetInt32().ShouldBe(FitsFrom);
        drawn.GetProperty("commitSha").GetString().ShouldBe(built.GetProperty("commitSha").GetString());
        drawn.GetProperty("mapTooLarge").ValueKind.ShouldBe(JsonValueKind.Null);
        drawn.GetProperty("canUseScale").GetBoolean().ShouldBeTrue();
        drawn.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        drawn.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);
        drawn.GetProperty("releaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        Steps(drawn).ShouldBe(["fetch", "inputs.main", "compile.main"]);

        // Nothing changed but the list of builds: no release, the same settings, and the build it
        // tried is still the link's latest.
        (await ReleasesAsync(linkId)).ShouldBe(releases);
        (await DefinitionAsync(linkId)).ShouldBe(definition);
        (await RunAsync(first)).GetProperty("superseded").GetBoolean().ShouldBeFalse();
        (await RunAsync(first)).GetProperty("canRetry").GetBoolean().ShouldBeTrue();
        var listed = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/runs");
        RunsOf(listed).Single(r => r.GetProperty("id").GetGuid() == trial).GetProperty("trialScale").GetInt32().ShouldBe(FitsFrom);

        // Its files are kept and downloaded as any build's are.
        var files = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{trial}/artefacts");
        var drawing = files.EnumerateArray().First(f => f.GetProperty("fileName").GetString()!.EndsWith(".pdf", StringComparison.Ordinal));
        (await world["owner"].Client.GetAsync($"/api/v1/pipeline-runs/{trial}/artefacts/{drawing.GetProperty("id").GetGuid()}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A trial is not run again; a scale is tried again instead.
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var change = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{trial}/scale-change");
        change.GetProperty("where").GetString().ShouldBe("settings");
        change.GetProperty("inSettings").GetBoolean().ShouldBeTrue();
        change.GetProperty("canEdit").GetBoolean().ShouldBeTrue();

        var used = await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null);
        used.StatusCode.ShouldBe(HttpStatusCode.OK, await used.Content.ReadAsStringAsync());
        JsonDocument.Parse(await DefinitionAsync(linkId)).RootElement.GetProperty("inputs").GetProperty("scale").GetInt32().ShouldBe(FitsFrom);

        // The next build reads what the trial read with the settings the trial was given: its
        // compile is the trial's, and it is the build that records the release.
        var calls = world.Compiler.Calls;
        var next = await world.BuildAsync(linkId);
        var release = await world.RunBuildAsync(next);
        world.Compiler.Calls.ShouldBe(calls);
        release.ShouldNotBeNull();
        var adopted = await RunAsync(next);
        adopted.GetProperty("status").GetString().ShouldBe("succeeded");
        adopted.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main")
            .GetProperty("reused").GetBoolean().ShouldBeTrue();
        adopted.GetProperty("mapTooLarge").ValueKind.ShouldBe(JsonValueKind.Null);
        (await ReleasesAsync(linkId)).ShouldBe(releases + 1);
    }

    [Fact]
    public async Task A_trial_is_refused_a_scale_out_of_range_one_not_smaller_a_build_whose_maps_were_drawn_and_a_busy_link()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document(scale: 500));
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);
        var client = world["owner"].Client;

        (await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 10 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 200_000 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var notSmaller = await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 500 });
        notSmaller.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PipelineRightsWorld.CodeAsync(notSmaller)).ShouldBe("pipeline_run.trial_scale_not_smaller");

        // A build that is not a trial has no scale to take.
        var notTrial = await client.GetAsync($"/api/v1/pipeline-runs/{first}/scale-change");
        notTrial.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(notTrial)).ShouldBe("pipeline_run.not_a_trial");

        // A link already building takes no trial.
        var building = await world.BuildAsync(linkId);
        var busy = await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = FitsFrom });
        busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(busy)).ShouldBe("pipeline_project.busy");
        await world.RunBuildAsync(building);

        // A trial that is still too large has no scale to take either.
        var tooSmall = await TryAsync(first, 1000);
        await world.RunBuildAsync(tooSmall);
        var notDrawn = await client.PostAsync($"/api/v1/pipeline-runs/{tooSmall}/scale-change", null);
        notDrawn.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(notDrawn)).ShouldBe("pipeline_run.trial_not_drawn");

        // The same repository drawn at a scale its map fits at: there is nothing smaller to try.
        var drawnLink = await LinkAsync(await world.CreateCaveAsync(), repository.Url, DefaultSettings.Document(scale: FitsFrom));
        var drawn = await world.BuildAsync(drawnLink);
        await world.RunBuildAsync(drawn);
        (await RunAsync(drawn)).GetProperty("canTryScale").GetBoolean().ShouldBeFalse();
        var fits = await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{drawn}/trial", new { scale = 5000 });
        fits.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(fits)).ShouldBe("pipeline_run.map_not_too_large");
    }

    [Fact]
    public async Task A_map_that_by_therions_own_limit_fits_at_no_scale_is_said_so_and_no_trial_is_offered_or_taken()
    {
        compiler.SaysMaximalScale = 750_000;
        var repository = world.Repository();
        var linkId = await LinkAsync(await world.CreateCaveAsync(), repository.Url, DefaultSettings.Document(scale: 500));
        var built = await world.BuildAsync(linkId);
        await world.RunBuildAsync(built);

        var run = await RunAsync(built);
        var tooLarge = run.GetProperty("mapTooLarge");
        tooLarge.GetProperty("noScaleFits").GetBoolean().ShouldBeTrue();
        tooLarge.GetProperty("maximalScale").GetInt32().ShouldBe(750_000);
        Proposals(tooLarge).ShouldBeEmpty();
        run.GetProperty("canTryScale").GetBoolean().ShouldBeFalse();

        var tried = await world["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{built}/trial", new { scale = 100_000 });
        tried.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(tried)).ShouldBe("pipeline_run.no_scale_fits");
    }

    [Fact]
    public async Task Trying_a_scale_takes_the_right_to_build_and_taking_it_the_right_to_edit_the_link()
    {
        await world.AddAsync("builder", GlobalRoles.Viewer);
        await world.AddAsync("linkOnly", GlobalRoles.Viewer);
        await world.AddAsync("nobody", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document(scale: 500));
        await world.GrantOnCaveAsync(caveId, (world["builder"].Id, "read, write", "allow"));
        await world.GrantOnLinkAsync(linkId,
            (world["builder"].Id, "read, execute"),
            (world["linkOnly"].Id, "read, write, execute"));
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);

        using (var anonymous = world.Anonymous)
        {
            (await anonymous.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = FitsFrom })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await anonymous.GetAsync($"/api/v1/pipeline-runs/{first}/scale-change")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await anonymous.PostAsync($"/api/v1/pipeline-runs/{first}/scale-change", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Seeing the link is not building it. Execute on the link is, without the cave's Write: a
        // trial writes nothing to the cave.
        await RefusedAsync(world["nobody"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = FitsFrom }), "403");
        (await RunAsync(first, "nobody")).GetProperty("canTryScale").GetBoolean().ShouldBeFalse();
        (await RunAsync(first, "linkOnly")).GetProperty("canTryScale").GetBoolean().ShouldBeTrue();

        // The fixture: the account that may build may try.
        (await RunAsync(first, "builder")).GetProperty("canTryScale").GetBoolean().ShouldBeTrue();
        var tried = await world["builder"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = FitsFrom });
        tried.StatusCode.ShouldBe(HttpStatusCode.Accepted, await tried.Content.ReadAsStringAsync());
        var trial = (await tried.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await world.RunBuildAsync(trial);

        // Building is not editing the settings: the builder sees the change and may not make it.
        var seen = await world["builder"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{trial}/scale-change");
        seen.GetProperty("canEdit").GetBoolean().ShouldBeFalse();
        (await RunAsync(trial, "builder")).GetProperty("canUseScale").GetBoolean().ShouldBeFalse();
        await RefusedAsync(world["builder"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null), "403");
        await RefusedAsync(world["nobody"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null), "403");
        JsonDocument.Parse(await DefinitionAsync(linkId)).RootElement.GetProperty("inputs").GetProperty("scale").GetInt32().ShouldBe(500);

        // The fixture: Write on the link is Edit, and the cave's Write is not asked of a settings change.
        (await RunAsync(trial, "linkOnly")).GetProperty("canUseScale").GetBoolean().ShouldBeTrue();
        var used = await world["linkOnly"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null);
        used.StatusCode.ShouldBe(HttpStatusCode.OK, await used.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_build_of_a_cave_whose_position_is_closed_to_the_account_is_not_there_to_try()
    {
        await world.AddAsync("hidden", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document(scale: 500));
        await world.GrantOnLinkAsync(linkId, (world["hidden"].Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveId, (world["hidden"].Id, "read, write", "allow"));
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);
        var trial = await TryAsync(first, FitsFrom);
        await world.RunBuildAsync(trial);

        var hidden = world["hidden"].Client;
        await RefusedAsync(hidden.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 5000 }), "404");
        await RefusedAsync(hidden.GetAsync($"/api/v1/pipeline-runs/{trial}/scale-change"), "404");
        await RefusedAsync(hidden.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null), "404");
    }

    [Fact]
    public async Task When_the_repositorys_pipeline_file_gives_the_scale_its_line_is_named_and_the_settings_are_not_changed()
    {
        const string file = "version: 1\nkind: therion-project\ninputs:\n  thconfig: thconfig\n  scale: 500\n";
        var repository = TestGitRepository.Create(world.FilesRoot);
        repository.Commit(
            ("thconfig", PipelineRightsWorld.InventedConfig), ("cave.th", PipelineRightsWorld.InventedSurvey),
            (PipelineDefinition.FileName, file));
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document());
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);
        (await RunAsync(first)).GetProperty("canTryScale").GetBoolean().ShouldBeTrue();
        var definition = await DefinitionAsync(linkId);

        var trial = await TryAsync(first, FitsFrom);
        await world.RunBuildAsync(trial);
        (await RunAsync(trial)).GetProperty("mapTooLarge").ValueKind.ShouldBe(JsonValueKind.Null);

        var change = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{trial}/scale-change");
        change.GetProperty("where").GetString().ShouldBe("pipeline-file");
        change.GetProperty("path").GetString().ShouldBe(PipelineDefinition.FileName);
        change.GetProperty("line").GetInt32().ShouldBe(5);
        change.GetProperty("text").GetString().ShouldBe($"scale: {FitsFrom}");
        change.GetProperty("adds").GetBoolean().ShouldBeFalse();
        change.GetProperty("inSettings").GetBoolean().ShouldBeFalse();

        var refused = await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe("pipeline_run.scale_in_repository");
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("line").GetInt32().ShouldBe(5);
        (await DefinitionAsync(linkId)).ShouldBe(definition);
    }

    [Fact]
    public async Task When_only_the_therion_layout_gives_the_scale_its_line_is_named_and_the_settings_may_give_it_instead()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId, repository.Url, DefaultSettings.Document());
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);
        (await RunAsync(first)).GetProperty("mapTooLarge").GetProperty("drawnAt").GetInt32().ShouldBe(500);
        var trial = await TryAsync(first, FitsFrom);
        await world.RunBuildAsync(trial);

        // The invented configuration's layout says "scale 1 500" on its fourth line.
        var change = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{trial}/scale-change");
        change.GetProperty("where").GetString().ShouldBe("layout");
        change.GetProperty("path").GetString().ShouldBe("thconfig");
        change.GetProperty("line").GetInt32().ShouldBe(4);
        change.GetProperty("text").GetString().ShouldBe($"scale 1 {FitsFrom}");
        change.GetProperty("inSettings").GetBoolean().ShouldBeTrue();

        var used = await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null);
        used.StatusCode.ShouldBe(HttpStatusCode.OK, await used.Content.ReadAsStringAsync());
        JsonDocument.Parse(await DefinitionAsync(linkId)).RootElement.GetProperty("inputs").GetProperty("scale").GetInt32().ShouldBe(FitsFrom);
    }

    private async Task<Guid> LinkAsync(Guid caveId, string url, System.Text.Json.Nodes.JsonObject definition)
    {
        var response = await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = url,
            branch = "main",
            definition,
            watching = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> TryAsync(Guid runId, int scale)
    {
        var response = await world["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/trial", new { scale });
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var trial = await response.Content.ReadFromJsonAsync<JsonElement>();
        trial.GetProperty("trialScale").GetInt32().ShouldBe(scale);
        return trial.GetProperty("id").GetGuid();
    }

    private Task<JsonElement> RunAsync(Guid runId, string by = "owner") =>
        world[by].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");

    private Task<int> ReleasesAsync(Guid linkId) =>
        world.DbAsync(db => db.PipelineReleases.AsNoTracking().CountAsync(r => r.PipelineProjectId == linkId));

    private Task<string> DefinitionAsync(Guid linkId) =>
        world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.Definition).SingleAsync());

    private static int[] Proposals(JsonElement tooLarge) =>
        [.. tooLarge.GetProperty("proposals").EnumerateArray().Select(p => p.GetProperty("scale").GetInt32())];

    private static string[] Steps(JsonElement run) =>
        [.. run.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("stepId").GetString()!)];

    private static IEnumerable<JsonElement> RunsOf(JsonElement listed) =>
        listed.ValueKind == JsonValueKind.Array ? listed.EnumerateArray() : listed.GetProperty("items").EnumerateArray();

    private static async Task RefusedAsync(Task<HttpResponseMessage> request, string verdict)
    {
        using var response = await request;
        (await PipelineRightsWorld.VerdictAsync(response)).ShouldBe(verdict, await response.Content.ReadAsStringAsync());
    }
}
