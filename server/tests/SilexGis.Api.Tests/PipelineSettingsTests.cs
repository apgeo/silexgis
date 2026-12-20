// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// A link's settings: given as a document from a form or as the text of a pipeline file, and only
/// so; each asked of the right to edit the link and none of the right to manage it; problems placed where they are; the template recorded only when the
/// settings take their sections from it; the repository's own file winning over every way; and the
/// settings written as a file building, once committed, to the definition they built from.
/// </summary>
/// <remarks>
/// A negative case proves its fixture: the same call succeeds for an account that holds the right.
/// Every repository and cave here is invented by the test.
/// </remarks>
public sealed class PipelineSettingsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Text = """
        version: 1
        kind: therion-project
        extends: silexgis/default@1
        inputs:
          thconfig: thconfig
          scale: 750
        """;

    private static readonly JsonObject Targets = JsonNode.Parse("""
        { "version": 1, "kind": "therion-project",
          "targets": [ { "id": "main", "thconfig": "thconfig", "scale": 250, "outputs": ["lox", "plan-pdf"] } ] }
        """)!.AsObject();

    private static readonly JsonObject Simple = JsonNode.Parse("""
        { "version": 1, "kind": "therion-project", "extends": "silexgis/default@1",
          "inputs": { "thconfig": "thconfig", "outputs": ["lox"] } }
        """)!.AsObject();

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task The_settings_are_saved_each_way_and_what_is_stored_builds()
    {
        var caveId = await world.CreateCaveAsync();
        var url = world.Repository().Url;
        var link = await world.LinkAsync(caveId, url);
        var linkId = link.GetProperty("id").GetGuid();

        // Linked with the shipped default template and a configuration.
        link.GetProperty("template").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        link.GetProperty("definition").GetProperty("extends").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        link.GetProperty("definition").GetProperty("inputs").GetProperty("thconfig").GetString().ShouldBe("thconfig");

        // The full form: targets of its own and no template.
        var full = await SaveAsync("owner", linkId, url, definition: Targets);
        full.GetProperty("template").ValueKind.ShouldBe(JsonValueKind.Null);
        full.GetProperty("definition").GetProperty("targets")[0].GetProperty("scale").GetInt32().ShouldBe(250);

        // The simple form: a template and its inputs.
        var simple = await SaveAsync("owner", linkId, url, definition: Simple);
        simple.GetProperty("template").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        // default@1 is kept as it is, and default@2 is shipped beside it: the link is told a newer one exists.
        simple.GetProperty("templateState").GetString().ShouldBe("newer");

        // The text: read as a file is, a configuration written as a number kept as the text it is.
        var text = await SaveAsync("owner", linkId, url, text: Text.Replace("thconfig: thconfig", "thconfig: 2024", StringComparison.Ordinal));
        var inputs = text.GetProperty("definition").GetProperty("inputs");
        inputs.GetProperty("thconfig").GetString().ShouldBe("2024");
        inputs.GetProperty("scale").GetInt32().ShouldBe(750);
        var stored = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.Definition).SingleAsync());
        JsonNode.Parse(stored)!["inputs"]!["thconfig"]!.GetValueKind().ShouldBe(JsonValueKind.String);

        // Whichever way they came, what is stored builds.
        await SaveAsync("owner", linkId, url, text: Text);
        var runId = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(runId)).ShouldNotBeNull();
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId))).DefinitionSource
            .ShouldBe(PipelineDefinitionSource.Project);
    }

    [Fact]
    public async Task Every_way_needs_the_right_to_edit_the_link_and_none_needs_the_right_to_manage_it()
    {
        await world.AddAsync("linkOnly", GlobalRoles.Viewer);
        await world.AddAsync("manager", GlobalRoles.Viewer);
        await world.AddAsync("reader", GlobalRoles.Viewer);
        var caveId = await world.CreateCaveAsync();
        var url = world.Repository().Url;
        var linkId = (await world.LinkAsync(caveId, url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["linkOnly"].Id, "read, write, execute"), (world["manager"].Id, "read, managePermissions"));

        foreach (var (definition, text) in Ways())
        {
            // Write on the link alone — no right over the cave and none to manage the link.
            (await SaveRawAsync("linkOnly", linkId, url, definition, text)).StatusCode.ShouldBe(HttpStatusCode.OK);

            foreach (var refused in new[] { "manager", "reader" })
            {
                var answer = await SaveRawAsync(refused, linkId, url, definition, text);
                answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refused);
            }
        }
    }

    [Fact]
    public async Task The_settings_are_given_exactly_one_way()
    {
        var caveId = await world.CreateCaveAsync();
        var url = world.Repository().Url;
        var linkId = (await world.LinkAsync(caveId, url)).GetProperty("id").GetGuid();

        (await SaveRawAsync("owner", linkId, url, Targets, Text)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SaveRawAsync("owner", linkId, url, null, null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Body(url, definition: new JsonArray())))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SaveRawAsync("owner", linkId, url, Targets, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Problems_are_answered_where_they_are_with_line_and_column_for_text()
    {
        var caveId = await world.CreateCaveAsync();
        var url = world.Repository().Url;
        var linkId = (await world.LinkAsync(caveId, url)).GetProperty("id").GetGuid();

        var text = await SaveRawAsync("owner", linkId, url, null, Text.Replace("scale: 750", "scale: large", StringComparison.Ordinal));
        var fromText = await ProblemAsync(text);
        fromText.GetProperty("code").GetString().ShouldBe(PipelineFile.TemplateInputsInvalid);
        fromText.GetProperty("line").GetInt32().ShouldBe(6);
        fromText.GetProperty("column").GetInt32().ShouldBe(10);
        fromText.GetProperty("pointer").GetString().ShouldBe("/inputs/scale");

        var document = Simple.DeepClone().AsObject();
        document["inputs"]!["scale"] = "large";
        var fromForm = await ProblemAsync(await SaveRawAsync("owner", linkId, url, document, null));
        fromForm.GetProperty("pointer").GetString().ShouldBe("/inputs/scale");
        fromForm.GetProperty("line").ValueKind.ShouldBe(JsonValueKind.Null);

        // Text the reader refuses outright, and a template nobody has.
        (await ProblemAsync(await SaveRawAsync("owner", linkId, url, null, "version: 1\nkind: &a therion-project\n")))
            .GetProperty("code").GetString().ShouldBe(PipelineFile.Anchor);
        var unknown = Simple.DeepClone().AsObject();
        unknown["extends"] = "local/nobody-has-it@1";
        (await ProblemAsync(await SaveRawAsync("owner", linkId, url, unknown, null)))
            .GetProperty("code").GetString().ShouldBe(PipelineFile.TemplateUnknown);

        // Nothing of a refused save is kept.
        var stored = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.Definition).SingleAsync());
        JsonNode.Parse(stored)!["inputs"]!["thconfig"]!.GetValue<string>().ShouldBe("thconfig");
    }

    [Fact]
    public async Task The_repositorys_own_file_wins_over_the_settings_whichever_way_they_came()
    {
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        repository.Commit(("therion/main.thconfig", PipelineRightsWorld.InventedConfig), ("therion/cave.th", PipelineRightsWorld.InventedSurvey),
            (PipelineDefinition.FileName, "version: 1\nkind: therion-project\ninputs:\n  thconfig: therion/main.thconfig\n"));
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var missing = Targets.DeepClone().AsObject();
        missing["targets"]![0]!["thconfig"] = "nowhere/main.thconfig";

        foreach (var (definition, text) in new (JsonObject?, string?)[]
        {
            (missing, null),
            (null, Text.Replace("thconfig: thconfig", "thconfig: nowhere/main.thconfig", StringComparison.Ordinal)),
        })
        {
            (await SaveRawAsync("owner", linkId, repository.Url, definition, text))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            var runId = await world.BuildAsync(linkId);
            (await world.RunBuildAsync(runId)).ShouldNotBeNull();
            var run = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
            run.DefinitionSource.ShouldBe(PipelineDefinitionSource.Repository);
            run.Status.ShouldBe(PipelineStatus.Succeeded);
        }
    }

    [Fact]
    public async Task The_settings_as_a_file_build_once_committed_to_the_definition_the_settings_built()
    {
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        var definition = Simple.DeepClone().AsObject();
        definition["inputs"]!["scale"] = 750;
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await SaveAsync("owner", linkId, repository.Url, definition: definition);

        var fromSettings = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(fromSettings)).ShouldNotBeNull();

        var file = await world["owner"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/definition/file");
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.Content.Headers.ContentType!.MediaType.ShouldBe("text/yaml");
        file.Content.Headers.ContentType.CharSet.ShouldBe("utf-8");
        file.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        file.Content.Headers.ContentDisposition.FileName!.Trim('"').ShouldBe(PipelineDefinition.FileName);
        file.Headers.CacheControl!.NoStore.ShouldBeTrue();
        file.Headers.CacheControl.Private.ShouldBeTrue();
        var text = await file.Content.ReadAsStringAsync();
        text.ShouldNotContain("http");

        repository.Commit((PipelineDefinition.FileName, text));
        var fromFile = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(fromFile)).ShouldNotBeNull();

        var runs = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == fromSettings || r.Id == fromFile).ToListAsync());
        var settingsRun = runs.Single(r => r.Id == fromSettings);
        var fileRun = runs.Single(r => r.Id == fromFile);
        settingsRun.DefinitionSource.ShouldBe(PipelineDefinitionSource.Project);
        fileRun.DefinitionSource.ShouldBe(PipelineDefinitionSource.Repository);
        fileRun.DefinitionHash.ShouldNotBeNull();
        fileRun.DefinitionHash.ShouldBe(settingsRun.DefinitionHash);
    }

    [Fact]
    public async Task The_file_is_answered_to_whoever_sees_the_link_and_to_nobody_else()
    {
        await world.AddAsync("reader", GlobalRoles.Viewer);
        var caveId = await world.CreateCaveAsync();
        var url = world.Repository().Url;
        var open = (await world.LinkAsync(caveId, url)).GetProperty("id").GetGuid();
        var closed = (await world.LinkAsync(caveId, url, visibility: "private")).GetProperty("id").GetGuid();

        (await world.Anonymous.GetAsync($"/api/v1/pipeline-projects/{open}/definition/file")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world["reader"].Client.GetAsync($"/api/v1/pipeline-projects/{closed}/definition/file")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world["reader"].Client.GetAsync($"/api/v1/pipeline-projects/{open}/definition/file")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world["owner"].Client.GetAsync($"/api/v1/pipeline-projects/{closed}/definition/file")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>The full form, the simple form and the text, each a valid save.</summary>
    private static IEnumerable<(JsonObject? Definition, string? Text)> Ways() =>
        [(Targets, null), (Simple, null), (null, Text)];

    private static object Body(string url, JsonNode? definition = null, string? text = null) => new
    {
        name = "Invented repository",
        repositoryUrl = url,
        branch = "main",
        clearToken = false,
        watching = false,
        definition,
        definitionText = text,
    };

    private Task<HttpResponseMessage> SaveRawAsync(
        string by, Guid linkId, string url, JsonObject? definition, string? text) =>
        world[by].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", Body(url, definition?.DeepClone(), text));

    private async Task<JsonElement> SaveAsync(string by, Guid linkId, string url, JsonObject? definition = null, string? text = null)
    {
        var response = await SaveRawAsync(by, linkId, url, definition, text);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(PipelineDefinition.InvalidCode);
        return body.GetProperty("problems")[0];
    }
}
