// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// The installation's templates: who may read and write them, a draft made by copying the shipped
/// template, edited, published and retired; each refusal; a published version that cannot be written
/// whichever way it is asked; what a link using a retired version may still do; how many links a
/// version is used by; and builds across versions — a compile reused when a new version resolves
/// alike, and one that a version published or retired under it leaves as it was.
/// </summary>
/// <remarks>
/// A negative case proves its fixture: the same call succeeds for an account that holds the right.
/// Every template, repository and cave here is invented by the test.
/// </remarks>
public sealed class PipelineTemplateTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Root = "/api/v1/pipelines/templates";

    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        await world.AddAsync("reader", GlobalRoles.Viewer);
        await world.AddAsync("administrators", GlobalRoles.Viewer);
        await world.JoinAdministratorsAsync("administrators");
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Every_route_needs_a_session()
    {
        var name = await PublishedAsync();
        var anonymous = world.Anonymous;
        var answers = new[]
        {
            await anonymous.GetAsync(Root),
            await anonymous.GetAsync($"{Root}/{name}/versions/1"),
            await anonymous.PostAsJsonAsync(Root, new { name = Name("anon"), copyFrom = PipelineDefinition.DefaultTemplate }),
            await anonymous.PostAsync($"{Root}/{name}/versions", null),
            await anonymous.PutAsJsonAsync($"{Root}/{name}/versions/1", Edit("A title")),
            await anonymous.PostAsync($"{Root}/{name}/versions/1/publish", null),
            await anonymous.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true }),
            await anonymous.DeleteAsync($"{Root}/{name}/versions/1"),
        };

        answers.Select(a => a.StatusCode).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Reading_needs_only_a_session_and_writing_needs_the_templates_right()
    {
        var reader = world["reader"].Client;
        (await reader.GetAsync(Root)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"{Root}/silexgis/default/versions/1")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var name = await PublishedAsync();
        var draft = await DraftAsync();
        var refused = new[]
        {
            await reader.PostAsJsonAsync(Root, new { name = Name("reader"), copyFrom = PipelineDefinition.DefaultTemplate }),
            await reader.PostAsync($"{Root}/{name}/versions", null),
            await reader.PutAsJsonAsync($"{Root}/{draft}/versions/1", Edit("A title")),
            await reader.PostAsync($"{Root}/{draft}/versions/1/publish", null),
            await reader.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true }),
            await reader.DeleteAsync($"{Root}/{draft}/versions/1"),
        };
        foreach (var answer in refused)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe("access.forbidden");
        }

        // The fixture: a member of the Administrators group, who is not a full administrator,
        // holds the templates' rights and does each of the same.
        var writer = world["administrators"].Client;
        (await writer.PostAsJsonAsync(Root, new { name = Name("group"), copyFrom = PipelineDefinition.DefaultTemplate }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await writer.PostAsync($"{Root}/{name}/versions", null)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await writer.PutAsJsonAsync($"{Root}/{draft}/versions/1", Edit("A title"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await writer.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await writer.DeleteAsync($"{Root}/{draft}/versions/1")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_reader_cannot_open_a_draft_or_see_it_listed()
    {
        var draft = await DraftAsync();
        var reader = world["reader"].Client;

        (await reader.GetAsync($"{Root}/{draft}/versions/1")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ListAsync(reader)).ShouldNotContain(t => t.GetProperty("name").GetString() == draft);

        // The fixture: the draft is there for whoever may write templates.
        (await world["admin"].Client.GetAsync($"{Root}/{draft}/versions/1")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(world["admin"].Client)).ShouldContain(t => t.GetProperty("name").GetString() == draft);
    }

    [Fact]
    public async Task A_copy_of_the_shipped_template_is_edited_published_retired_and_brought_back()
    {
        var admin = world["admin"].Client;
        var name = Name("copy");
        var created = await admin.PostAsJsonAsync(Root, new { name, copyFrom = PipelineDefinition.DefaultTemplate });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var draft = await created.Content.ReadFromJsonAsync<JsonElement>();
        draft.GetProperty("reference").GetString().ShouldBe($"{name}@1");
        draft.GetProperty("state").GetString().ShouldBe("draft");
        draft.GetProperty("builtIn").GetBoolean().ShouldBeFalse();
        draft.GetProperty("copiedFrom").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        created.Headers.Location!.ToString().ShouldBe($"{Root}/{name}/versions/1");

        // An input added, and its place in the body.
        var inputs = JsonNode.Parse(draft.GetProperty("inputs").GetRawText())!.AsObject();
        inputs["properties"]!["title-page"] = JsonNode.Parse("""{ "type": "boolean", "title": "Title page", "default": false }""");
        var edited = await admin.PutAsJsonAsync($"{Root}/{name}/versions/1", new
        {
            title = "The club's way of building",
            description = "Invented for a test.",
            inputs,
            body = JsonNode.Parse(draft.GetProperty("body").GetRawText()),
            example = JsonNode.Parse("""{ "thconfig": "thconfig", "title-page": true }"""),
        });
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        var after = await edited.Content.ReadFromJsonAsync<JsonElement>();
        after.GetProperty("title").GetString().ShouldBe("The club's way of building");
        after.GetProperty("inputs").GetProperty("properties").TryGetProperty("title-page", out _).ShouldBeTrue();

        var published = await admin.PostAsync($"{Root}/{name}/versions/1/publish", null);
        published.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("published");
        (await ListAsync(world["reader"].Client)).ShouldContain(t => t.GetProperty("reference").GetString() == $"{name}@1");

        var retired = await admin.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true });
        (await retired.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("retired");
        var back = await admin.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = false });
        (await back.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("published");

        // The next version starts as a copy of this one.
        var next = await admin.PostAsync($"{Root}/{name}/versions", null);
        next.StatusCode.ShouldBe(HttpStatusCode.Created);
        var second = await next.Content.ReadFromJsonAsync<JsonElement>();
        second.GetProperty("version").GetInt32().ShouldBe(2);
        second.GetProperty("title").GetString().ShouldBe("The club's way of building");
        second.GetProperty("copiedFrom").GetString().ShouldBe($"{name}@1");
    }

    [Fact]
    public async Task A_templates_inputs_come_back_in_the_order_the_author_wrote_them()
    {
        // Written z, a, m: neither alphabetical nor by length, which is how jsonb and the canonical
        // form would each give them back. The form asks the inputs in this order.
        var document = PipelineTemplateRulesTests.Valid();
        document["inputs"] = JsonNode.Parse("""
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["z"],
              "properties": {
                "z": { "type": "string", "minLength": 1, "maxLength": 200, "title": "Configuration" },
                "a": { "type": "integer", "minimum": 100, "maximum": 5000, "default": 500, "title": "Scale" },
                "m": { "type": "string", "maxLength": 40, "title": "Target name" }
              }
            }
            """);
        document["body"] = JsonNode.Parse("""{ "targets": [ { "id": "main", "thconfig": { "$input": "z" }, "scale": { "$input": "a" } } ] }""");
        document["example"] = JsonNode.Parse("""{ "z": "invented/main.thconfig", "a": 1000, "m": "main" }""");
        var admin = world["admin"].Client;
        var name = Name("order");
        var created = await admin.PostAsJsonAsync(Root, new { name, document });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await admin.PostAsync($"{Root}/{name}/versions/1/publish", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        static string[] Keys(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];
        var read = await world["reader"].Client.GetFromJsonAsync<JsonElement>($"{Root}/{name}/versions/1");
        Keys(read.GetProperty("inputs").GetProperty("properties")).ShouldBe(["z", "a", "m"]);
        Keys(read.GetProperty("example")).ShouldBe(["z", "a", "m"]);

        // A new version is a copy of the stored one, so it keeps the order too.
        var next = await admin.PostAsync($"{Root}/{name}/versions", null);
        next.StatusCode.ShouldBe(HttpStatusCode.Created);
        Keys((await next.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("inputs").GetProperty("properties")).ShouldBe(["z", "a", "m"]);

        // What a version means is still compared in the canonical form: the same inputs written in
        // another order hash the same.
        var row = await world.DbAsync(db => db.PipelineTemplates.SingleAsync(t => t.Name == name && t.Version == 1));
        var reordered = JsonNode.Parse(row.InputsSchema)!.AsObject();
        var properties = reordered["properties"]!.AsObject();
        var resorted = new JsonObject(properties.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        reordered["properties"] = resorted;
        PipelineTemplateStore.ContentHash(row.Kind, reordered.ToJsonString(), row.Body).ShouldBe(row.ContentHash);
    }

    [Fact]
    public async Task Each_refusal_has_its_code()
    {
        var admin = world["admin"].Client;
        var name = await PublishedAsync();
        var draft = await DraftAsync();

        await ShouldBe(await admin.GetAsync($"{Root}/local/nothing-{suffix}/versions/1"), HttpStatusCode.NotFound, "pipeline_template.not_found");
        await ShouldBe(await admin.GetAsync($"{Root}/Local/X/versions/1"), HttpStatusCode.NotFound, "pipeline_template.not_found");
        await ShouldBe(
            await admin.PostAsJsonAsync(Root, new { name = Name("none"), copyFrom = $"local/nothing-{suffix}@1" }),
            HttpStatusCode.NotFound, "pipeline_template.not_found");
        await ShouldBe(
            await admin.PostAsJsonAsync(Root, new { name = Name("from-draft"), copyFrom = $"{draft}@1" }),
            HttpStatusCode.NotFound, "pipeline_template.not_found");
        await ShouldBe(
            await admin.PostAsJsonAsync(Root, new { name, copyFrom = PipelineDefinition.DefaultTemplate }),
            HttpStatusCode.Conflict, "pipeline_template.name_taken");
        await ShouldBe(
            await admin.PostAsJsonAsync(Root, new { name = "silexgis/mine", copyFrom = PipelineDefinition.DefaultTemplate }),
            HttpStatusCode.Conflict, "pipeline_template.built_in");
        await ShouldBe(await admin.PutAsJsonAsync($"{Root}/silexgis/default/versions/1", Edit("Mine")), HttpStatusCode.Conflict, "pipeline_template.built_in");
        await ShouldBe(await admin.PostAsync($"{Root}/silexgis/default/versions", null), HttpStatusCode.Conflict, "pipeline_template.built_in");
        await ShouldBe(await admin.PostAsync($"{Root}/{name}/versions/1/publish", null), HttpStatusCode.Conflict, "pipeline_template.not_draft");
        await ShouldBe(await admin.DeleteAsync($"{Root}/{name}/versions/1"), HttpStatusCode.Conflict, "pipeline_template.not_draft");
        await ShouldBe(
            await admin.PutAsJsonAsync($"{Root}/{draft}/versions/1/retired", new { retired = true }),
            HttpStatusCode.Conflict, "pipeline_template.is_draft");
        (await admin.PostAsync($"{Root}/{name}/versions", null)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await ShouldBe(await admin.PostAsync($"{Root}/{name}/versions", null), HttpStatusCode.Conflict, "pipeline_template.draft_exists");

        // A template the check refuses is answered with each problem's own code and place.
        var invalid = await admin.PutAsJsonAsync($"{Root}/{draft}/versions/1", new
        {
            title = "Invalid",
            inputs = JsonNode.Parse("""{ "type": "object", "additionalProperties": false, "properties": { "x": { "type": "string", "title": "X", "pattern": "a" } } }"""),
            body = JsonNode.Parse("""{ "targets": [ { "id": "main", "thconfig": { "$input": "x" } } ] }"""),
            example = JsonNode.Parse("""{ "x": "thconfig" }"""),
        });
        await ShouldBe(invalid, HttpStatusCode.UnprocessableEntity, "pipeline_template.invalid");
        var problem = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("problems")[0];
        problem.GetProperty("code").GetString().ShouldBe("pipeline_template.inputs_schema");
        problem.GetProperty("pointer").GetString().ShouldBe("/inputs/properties/x");

        // Body validation answers 400 before any of it.
        (await admin.PutAsJsonAsync($"{Root}/{draft}/versions/1/retired", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync(Root, new { name = Name("both"), copyFrom = PipelineDefinition.DefaultTemplate, document = new { } }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_limits_are_answered_as_a_conflict()
    {
        var admin = world["admin"].Client;
        var name = await PublishedAsync();
        await world.DbAsync(db => db.PipelineTemplates.Where(t => t.Name == name)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Version, PipelineTemplates.MaxVersion)));
        await ShouldBe(await admin.PostAsync($"{Root}/{name}/versions", null), HttpStatusCode.Conflict, "pipeline_template.limit");

        // Two hundred names, invented straight into the table, and taken away again after.
        var existing = await world.DbAsync(db => db.PipelineTemplates.Select(t => t.Name).Distinct().CountAsync());
        var filler = Enumerable.Range(0, PipelineTemplateLimits.MaxNames - existing).Select(i => $"local/filler-{suffix}-{i}").ToList();
        await world.DbAsync(async db =>
        {
            var source = await db.PipelineTemplates.AsNoTracking().FirstAsync(t => t.Name == name);
            db.PipelineTemplates.AddRange(filler.Select(n => new PipelineTemplateVersion
            {
                Name = n,
                Version = 1,
                Kind = source.Kind,
                Title = source.Title,
                InputsSchema = source.InputsSchema,
                Body = source.Body,
                Example = source.Example,
                ContentHash = source.ContentHash,
                State = PipelineTemplateState.Published,
            }));
            await db.SaveChangesAsync();
        });
        try
        {
            await ShouldBe(
                await admin.PostAsJsonAsync(Root, new { name = Name("over"), copyFrom = PipelineDefinition.DefaultTemplate }),
                HttpStatusCode.Conflict, "pipeline_template.limit");
        }
        finally
        {
            await world.DbAsync(db => db.PipelineTemplates.Where(t => filler.Contains(t.Name)).ExecuteDeleteAsync());
        }

        (await admin.PostAsJsonAsync(Root, new { name = Name("under"), copyFrom = PipelineDefinition.DefaultTemplate }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_published_versions_document_cannot_be_written_through_the_route_or_the_store()
    {
        var name = await PublishedAsync();
        var before = await world.DbAsync(db => db.PipelineTemplates.AsNoTracking().SingleAsync(t => t.Name == name));

        await ShouldBe(
            await world["admin"].Client.PutAsJsonAsync($"{Root}/{name}/versions/1", Edit("Changed after publishing")),
            HttpStatusCode.Conflict, "pipeline_template.not_draft");

        // And asked of the store directly, as any other code that writes a version would ask it.
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var store = scope.ServiceProvider.GetRequiredService<PipelineTemplateStore>();
            var row = await db.PipelineTemplates.SingleAsync(t => t.Name == name);
            var document = PipelineTemplateRulesTests.Valid();
            document["title"] = "Changed after publishing";
            Should.Throw<PipelineTemplateStateException>(() => store.WriteDraft(row, document)).Code.ShouldBe("pipeline_template.not_draft");
            await db.SaveChangesAsync();
        }

        var after = await world.DbAsync(db => db.PipelineTemplates.AsNoTracking().SingleAsync(t => t.Name == name));
        after.Title.ShouldBe(before.Title);
        after.Body.ShouldBe(before.Body);
        after.ContentHash.ShouldBe(before.ContentHash);
        after.UpdatedAt.ShouldBe(before.UpdatedAt);

        // The fixture: the same edit of a draft is written.
        var draft = await DraftAsync();
        (await world["admin"].Client.PutAsJsonAsync($"{Root}/{draft}/versions/1", Edit("Changed while a draft")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_link_using_a_retired_version_still_builds_and_choosing_it_anew_is_refused()
    {
        var name = await PublishedAsync();
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        var link = await LinkAsync(caveId, repository.Url, Extends($"{name}@1"));
        var linkId = link.GetProperty("id").GetGuid();
        link.GetProperty("template").GetString().ShouldBe($"{name}@1");
        link.GetProperty("templateState").GetString().ShouldBe("current");

        (await world["admin"].Client.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var runId = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(runId)).ShouldNotBeNull();

        // Saved again as it is, the link keeps the version it uses, and says it is retired.
        var kept = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", Body(repository.Url, Extends($"{name}@1")));
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        (await kept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("templateState").GetString().ShouldBe("retired");

        // Chosen anew, by another link, it is refused; brought back, it is chosen.
        var chosen = await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Body(repository.Url, Extends($"{name}@1")));
        await ShouldBe(chosen, HttpStatusCode.UnprocessableEntity, "pipeline_template.retired");
        (await world["admin"].Client.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = false }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Body(repository.Url, Extends($"{name}@1"))))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Used_by_counts_a_link_that_takes_its_sections_and_not_one_that_gives_its_own()
    {
        var name = await PublishedAsync();
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        var uses = await LinkAsync(caveId, repository.Url, Extends($"{name}@1"));
        var own = Extends($"{name}@1");
        own["targets"] = JsonNode.Parse("""[ { "id": "main", "thconfig": "thconfig" } ]""");
        var givesItsOwn = await LinkAsync(caveId, repository.Url, own);

        uses.GetProperty("template").GetString().ShouldBe($"{name}@1");
        givesItsOwn.GetProperty("template").ValueKind.ShouldBe(JsonValueKind.Null);
        givesItsOwn.GetProperty("templateState").ValueKind.ShouldBe(JsonValueKind.Null);
        (await world.DbAsync(db => db.PipelineProjects.CountAsync(p => p.Template == $"{name}@1"))).ShouldBe(1);

        var forWriter = await world["admin"].Client.GetFromJsonAsync<JsonElement>($"{Root}/{name}/versions/1");
        forWriter.GetProperty("usedByLinks").GetInt32().ShouldBe(1);
        (await ListAsync(world["admin"].Client)).Single(t => t.GetProperty("reference").GetString() == $"{name}@1")
            .GetProperty("usedByLinks").GetInt32().ShouldBe(1);
        var forReader = await world["reader"].Client.GetFromJsonAsync<JsonElement>($"{Root}/{name}/versions/1");
        forReader.GetProperty("usedByLinks").ValueKind.ShouldBe(JsonValueKind.Null);
        forReader.GetProperty("usedByOthers").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Used_by_counts_only_the_links_the_writer_could_open_and_says_whether_others_use_it()
    {
        // A writer of templates who places no protected cave: a link on one is out of their sight.
        var writer = await TemplateRightsAsync("writer", AccessAction.Read | AccessAction.Write | AccessAction.Create);
        var name = await PublishedAsync();
        var repository = world.Repository();
        await LinkAsync(await world.CreateCaveAsync(), repository.Url, Extends($"{name}@1"));
        await LinkAsync(await world.CreateCaveAsync(locationProtected: true), repository.Url, Extends($"{name}@1"));
        (await world.DbAsync(db => db.PipelineProjects.CountAsync(p => p.Template == $"{name}@1"))).ShouldBe(2);

        async Task Says(HttpClient client, int seen, bool others)
        {
            var single = await client.GetFromJsonAsync<JsonElement>($"{Root}/{name}/versions/1");
            var listed = (await ListAsync(client)).Single(t => t.GetProperty("reference").GetString() == $"{name}@1");
            foreach (var answer in new[] { single, listed })
            {
                answer.GetProperty("usedByLinks").GetInt32().ShouldBe(seen);
                answer.GetProperty("usedByOthers").GetBoolean().ShouldBe(others);
            }
        }

        await Says(writer, seen: 1, others: true);
        await Says(world["admin"].Client, seen: 2, others: false);
    }

    [Fact]
    public async Task A_request_refused_for_what_it_asks_does_not_say_whether_its_name_is_taken()
    {
        // May make templates and not write them, so is never shown a draft.
        var maker = await TemplateRightsAsync("maker", AccessAction.Read | AccessAction.Create);
        var draft = await DraftAsync();
        (await maker.GetAsync($"{Root}/{draft}/versions/1")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var invalid = PipelineTemplateRulesTests.Valid();
        invalid["inputs"]!["properties"]!["config"]!["pattern"] = "^a";
        await ShouldBe(await maker.PostAsJsonAsync(Root, new { name = draft, document = invalid }),
            HttpStatusCode.UnprocessableEntity, "pipeline_template.invalid");
        await ShouldBe(await maker.PostAsJsonAsync(Root, new { name = draft, copyFrom = $"{draft}@1" }),
            HttpStatusCode.NotFound, "pipeline_template.not_found");

        // A request that would be made learns that the name is taken: an installation has one
        // template of a name, so that much cannot be kept from whoever may make one.
        await ShouldBe(await maker.PostAsJsonAsync(Root, new { name = draft, document = PipelineTemplateRulesTests.Valid() }),
            HttpStatusCode.Conflict, "pipeline_template.name_taken");
    }

    [Fact]
    public async Task A_compile_is_reused_when_a_new_version_resolves_alike_and_made_again_when_it_does_not()
    {
        var name = await PublishedAsync();
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        var link = await LinkAsync(caveId, repository.Url, Extends($"{name}@1"));
        var linkId = link.GetProperty("id").GetGuid();
        (await world.RunBuildAsync(await world.BuildAsync(linkId))).ShouldNotBeNull();
        var compiled = world.Compiler.Calls;
        compiled.ShouldBe(1);

        // Version 2 says the same in other words: a new title, and an input nobody gives.
        await NewPublishedVersionAsync(name, 2, d =>
        {
            d["title"] = "Said again";
            d["inputs"]!["properties"]!["unused"] = JsonNode.Parse("""{ "type": "boolean", "title": "Unused" }""");
        });
        (await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects"))[0]
            .GetProperty("templateState").GetString().ShouldBe("newer");
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", Body(repository.Url, Extends($"{name}@2"))))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(second)).ShouldNotBeNull();
        world.Compiler.Calls.ShouldBe(compiled);
        (await StepAsync(second, "compile.main")).GetProperty("reused").GetBoolean().ShouldBeTrue();

        // Version 3 resolves to another scale: compiled again.
        await NewPublishedVersionAsync(name, 3, d => d["inputs"]!["properties"]!["scale"]!["default"] = 750);
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", Body(repository.Url, Extends($"{name}@3"))))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.RunBuildAsync(await world.BuildAsync(linkId))).ShouldNotBeNull();
        world.Compiler.Calls.ShouldBe(compiled + 1);
    }

    [Fact]
    public async Task A_version_published_or_retired_while_a_build_waits_changes_nothing_of_that_build()
    {
        var name = await PublishedAsync();
        var caveId = await world.CreateCaveAsync();
        var repository = world.Repository();
        var linkId = (await LinkAsync(caveId, repository.Url, Extends($"{name}@1"))).GetProperty("id").GetGuid();
        var runId = await world.BuildAsync(linkId);

        await NewPublishedVersionAsync(name, 2, d => d["inputs"]!["properties"]!["scale"]!["default"] = 750);
        (await world["admin"].Client.PutAsJsonAsync($"{Root}/{name}/versions/1/retired", new { retired = true }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        (await world.RunBuildAsync(runId)).ShouldNotBeNull();
        var run = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("template").GetString().ShouldBe($"{name}@1");
    }

    private string Name(string what) => $"local/{what}-{suffix}";

    /// <summary>A signed-in account holding <paramref name="actions"/> over templates by an entry of its own, and nothing else but a viewer's.</summary>
    private async Task<HttpClient> TemplateRightsAsync(string name, AccessAction actions)
    {
        var account = await world.AddAsync(name, GlobalRoles.Viewer);
        await world.DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = account.Id,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.PipelineTemplates,
                Actions = actions,
                ScopeKind = AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        });
        return account.Client;
    }

    private static object Edit(string title) => new
    {
        title,
        description = (string?)null,
        inputs = PipelineTemplateRulesTests.Valid()["inputs"],
        body = PipelineTemplateRulesTests.Valid()["body"],
        example = PipelineTemplateRulesTests.Valid()["example"],
    };

    private static JsonObject Extends(string reference) => new()
    {
        ["version"] = 1,
        ["kind"] = PipelineDefinition.TherionProjectKind,
        ["extends"] = reference,
        ["inputs"] = new JsonObject { ["config"] = "thconfig" },
    };

    private static object Body(string url, JsonObject definition) => new
    {
        name = "Invented repository",
        repositoryUrl = url,
        branch = "main",
        clearToken = false,
        watching = false,
        definition,
    };

    private async Task<JsonElement> LinkAsync(Guid caveId, string url, JsonObject definition)
    {
        var response = await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Body(url, definition));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>A draft of an invented template, version 1; answers its name.</summary>
    private async Task<string> DraftAsync()
    {
        var name = Name($"draft{Guid.NewGuid().ToString("N")[..6]}");
        var response = await world["admin"].Client.PostAsJsonAsync(Root, new { name, document = PipelineTemplateRulesTests.Valid() });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return name;
    }

    /// <summary>An invented template with version 1 published; answers its name.</summary>
    private async Task<string> PublishedAsync()
    {
        var name = await DraftAsync();
        (await world["admin"].Client.PostAsync($"{Root}/{name}/versions/1/publish", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return name;
    }

    private async Task NewPublishedVersionAsync(string name, int version, Action<JsonObject> change)
    {
        var admin = world["admin"].Client;
        (await admin.PostAsync($"{Root}/{name}/versions", null)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var document = PipelineTemplateRulesTests.Valid();
        change(document);
        var edited = await admin.PutAsJsonAsync($"{Root}/{name}/versions/{version}", new
        {
            title = document["title"]!.GetValue<string>(),
            inputs = document["inputs"],
            body = document["body"],
            example = document["example"],
        });
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        (await admin.PostAsync($"{Root}/{name}/versions/{version}/publish", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<JsonElement> StepAsync(Guid runId, string stepId)
    {
        var run = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        return run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == stepId);
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>(Root)).EnumerateArray()];

    private static async Task ShouldBe(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(code);
    }
}
