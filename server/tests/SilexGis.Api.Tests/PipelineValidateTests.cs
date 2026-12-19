// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.ActivityLog;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.PipelineLint;

namespace SilexGis.Api.Tests;

/// <summary>
/// Checking a pipeline definition without building it: who may ask, what the answer says of a valid
/// text, an invalid one, one extending an installation's template and one extending a retired
/// version; what is refused before anything is read; a draft tried by its author and by nobody else;
/// that nothing is ever written; and the two schemas served as the command-line checker prints them.
/// </summary>
/// <remarks>
/// A negative case proves its fixture: the same call succeeds for an account that holds the right.
/// Every definition and template here is invented by the test.
/// </remarks>
public sealed class PipelineValidateTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/pipelines/validate";
    private const string Templates = "/api/v1/pipelines/templates";

    private const string ValidText = """
        version: 1
        kind: therion-project
        extends: silexgis/default@1
        inputs:
          thconfig: cave/thconfig
          scale: 500
        """;

    private const string InvalidText = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: ../outside/thconfig
        """;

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
    public async Task The_route_needs_a_session()
    {
        (await world.Anonymous.PostAsJsonAsync(Route, new { text = ValidText })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // The fixture: the same body is answered to any account.
        (await world["reader"].Client.PostAsJsonAsync(Route, new { text = ValidText })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Any_account_hears_what_a_valid_text_resolves_to_and_what_was_not_checked()
    {
        var answer = await ValidateAsync(world["reader"].Client, new { text = ValidText });

        answer.GetProperty("valid").GetBoolean().ShouldBeTrue();
        answer.GetProperty("problems").GetArrayLength().ShouldBe(0);
        answer.GetProperty("template").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        answer.GetProperty("templateState").GetString().ShouldBe("published");
        var target = answer.GetProperty("targets").EnumerateArray().ShouldHaveSingleItem();
        target.GetProperty("thconfig").GetString().ShouldBe("cave/thconfig");
        target.GetProperty("scale").GetInt32().ShouldBe(500);
        Codes(answer, "warnings").ShouldBe([PipelineValidateEndpoints.RepositoryUncheckedCode]);
    }

    [Fact]
    public async Task An_invalid_text_is_answered_with_its_problems_where_they_are_and_a_document_without_lines()
    {
        var text = await ValidateAsync(world["reader"].Client, new { text = InvalidText });
        text.GetProperty("valid").GetBoolean().ShouldBeFalse();
        text.GetProperty("template").ValueKind.ShouldBe(JsonValueKind.Null);
        text.GetProperty("targets").GetArrayLength().ShouldBe(0);
        var problem = text.GetProperty("problems").EnumerateArray().ShouldHaveSingleItem();
        problem.GetProperty("code").GetString().ShouldBe(PipelineFile.PathRefused);
        problem.GetProperty("line").GetInt32().ShouldBe(5);
        problem.GetProperty("pointer").GetString().ShouldBe("/targets/0/thconfig");
        Codes(text, "warnings").ShouldBe([PipelineValidateEndpoints.RepositoryUncheckedCode]);

        var document = await ValidateAsync(world["reader"].Client, new
        {
            document = new { version = 1, kind = "therion-project", targets = new[] { new { id = "main", thconfig = "../outside/thconfig" } } },
        });
        var fromDocument = document.GetProperty("problems").EnumerateArray().ShouldHaveSingleItem();
        fromDocument.GetProperty("code").GetString().ShouldBe(PipelineFile.PathRefused);
        fromDocument.GetProperty("line").ValueKind.ShouldBe(JsonValueKind.Null);

        // A text the reader refuses is answered the same way, not as an error of the route.
        var refused = await ValidateAsync(world["reader"].Client, new { text = "a: &anchor 1\nb: *anchor\n" });
        refused.GetProperty("valid").GetBoolean().ShouldBeFalse();
        Codes(refused, "problems").ShouldBe([PipelineFile.Anchor]);
    }

    [Fact]
    public async Task A_local_template_is_warned_about_and_so_is_a_retired_version()
    {
        var name = await PublishedAsync();
        var body = new { document = Extends($"{name}@1") };

        var local = await ValidateAsync(world["reader"].Client, body);
        local.GetProperty("valid").GetBoolean().ShouldBeTrue(local.ToString());
        local.GetProperty("template").GetString().ShouldBe($"{name}@1");
        local.GetProperty("templateState").GetString().ShouldBe("published");
        Codes(local, "warnings").ShouldBe([PipelineFileCheck.TemplateLocalCode, PipelineValidateEndpoints.RepositoryUncheckedCode]);

        (await world["admin"].Client.PutAsJsonAsync($"{Templates}/{name}/versions/1/retired", new { retired = true }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var retired = await ValidateAsync(world["reader"].Client, body);
        retired.GetProperty("valid").GetBoolean().ShouldBeTrue();
        retired.GetProperty("templateState").GetString().ShouldBe("retired");
        Codes(retired, "warnings").ShouldBe([
            PipelineFileCheck.TemplateRetiredCode, PipelineFileCheck.TemplateLocalCode, PipelineValidateEndpoints.RepositoryUncheckedCode,
        ]);
    }

    [Fact]
    public async Task A_body_that_is_too_large_or_gives_the_definition_twice_or_not_at_all_is_refused_before_it_is_read()
    {
        var client = world["reader"].Client;
        var tooLarge = "# " + new string('x', PipelineFile.MaxBytes) + "\n" + ValidText;
        var refused = new[]
        {
            await client.PostAsJsonAsync(Route, new { text = tooLarge }),
            await client.PostAsJsonAsync(Route, new { text = ValidText, document = new { version = 1 } }),
            await client.PostAsJsonAsync(Route, new { draft = "local/x@1" }),
            await client.PostAsJsonAsync(Route, new { document = new[] { 1 } }),
            await client.PostAsJsonAsync(Route, new { text = ValidText, draft = "silexgis/default@1" }),
            await client.PostAsJsonAsync(Route, new { text = ValidText, draft = "not a reference" }),
        };

        refused.Select(r => r.StatusCode).ShouldAllBe(s => s == HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_draft_is_tried_only_by_those_who_may_write_templates()
    {
        var draft = await DraftAsync();
        var body = new { document = Extends($"{draft}@1"), draft = $"{draft}@1" };

        var reader = await world["reader"].Client.PostAsJsonAsync(Route, body);
        reader.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(reader)).ShouldBe(PipelineTemplateEndpoints.ForbiddenCode);

        // The fixture: a member of the Administrators group, who is not a full administrator, tries it.
        var tried = await ValidateAsync(world["administrators"].Client, body);
        tried.GetProperty("valid").GetBoolean().ShouldBeTrue(tried.ToString());
        tried.GetProperty("template").GetString().ShouldBe($"{draft}@1");
        tried.GetProperty("templateState").GetString().ShouldBe("draft");
        tried.GetProperty("targets").EnumerateArray().ShouldHaveSingleItem().GetProperty("thconfig").GetString().ShouldBe("thconfig");
    }

    [Fact]
    public async Task A_draft_resolves_for_nobody_unless_it_is_named_and_the_name_must_be_a_draft()
    {
        var draft = await DraftAsync();
        var published = await PublishedAsync();
        var admin = world["admin"].Client;

        // Not named: the draft is unknown, even to an administrator.
        var unnamed = await ValidateAsync(admin, new { document = Extends($"{draft}@1") });
        unnamed.GetProperty("valid").GetBoolean().ShouldBeFalse();
        Codes(unnamed, "problems").ShouldBe([PipelineFile.TemplateUnknown]);

        foreach (var reference in new[] { $"{published}@1", $"{draft}@2", $"local/nothing-{suffix}@1" })
        {
            var answer = await admin.PostAsJsonAsync(Route, new { document = Extends($"{draft}@1"), draft = reference });
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound, reference);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(PipelineTemplateEndpoints.NotFoundCode);
        }

        // The fixture: the draft's own reference is found.
        (await admin.PostAsJsonAsync(Route, new { document = Extends($"{draft}@1"), draft = $"{draft}@1" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Nothing_is_written_whatever_is_checked_or_tried()
    {
        var draft = await DraftAsync();
        var published = await PublishedAsync();
        var before = await StateAsync(draft);

        var admin = world["admin"].Client;
        await ValidateAsync(admin, new { text = ValidText });
        await ValidateAsync(admin, new { text = InvalidText });
        await ValidateAsync(admin, new { document = Extends($"{published}@1") });
        await ValidateAsync(admin, new { document = Extends($"{draft}@1"), draft = $"{draft}@1" });
        await ValidateAsync(admin, new { text = $"version: 1\nkind: therion-project\nextends: {draft}@1\ninputs:\n  config: thconfig\n", draft = $"{draft}@1" });

        (await StateAsync(draft)).ShouldBe(before);

        // And the draft still resolves for nobody: no link can be saved over it.
        var caveId = await world.CreateCaveAsync();
        var link = await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = "https://example.invalid/invented.git",
            branch = "main",
            clearToken = false,
            watching = false,
            definition = Extends($"{draft}@1"),
        });
        link.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public void The_route_is_classed_as_a_read_in_the_activity_log() =>
        ActivityRoutes.ClassOf("validatePipelineDefinition", "POST").ShouldBe(ActivityRouteClass.ReadShaped);

    [Fact]
    public async Task Both_schemas_are_served_exactly_as_the_checker_prints_them()
    {
        var client = world["reader"].Client;
        foreach (var name in PipelineSchemas.Published.Keys)
        {
            var served = await client.GetAsync($"/api/v1/pipelines/schema/{name}");
            served.StatusCode.ShouldBe(HttpStatusCode.OK, name);
            served.Content.Headers.ContentType!.MediaType.ShouldBe(PipelineRunEndpoints.SchemaContentType);
            var bytes = await served.Content.ReadAsByteArrayAsync();

            var printed = new StringWriter();
            LintProgram.Run(["--print-schema", name], printed, TextWriter.Null, Directory.GetCurrentDirectory()).ShouldBe(LintProgram.ExitClean);
            bytes.ShouldBe(System.Text.Encoding.UTF8.GetBytes(printed.ToString()), name);

            // A second read with the tag is answered with no body.
            using var again = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/pipelines/schema/{name}");
            again.Headers.IfNoneMatch.Add(served.Headers.ETag!);
            (await client.SendAsync(again)).StatusCode.ShouldBe(HttpStatusCode.NotModified);
        }

        var status = await client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        status.GetProperty("fileSchema").GetString().ShouldBe("therion-1.json");
        status.GetProperty("templateSchema").GetString().ShouldBe(PipelineTemplateSchema.Name);
        (await client.GetAsync("/api/v1/pipelines/schema/run-plan-2.json")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task With_builds_switched_off_the_route_and_the_schemas_are_not_there()
    {
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, enabled: false);
        var admin = off["admin"].Client;

        (await admin.PostAsJsonAsync(Route, new { text = ValidText })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var name in PipelineSchemas.Published.Keys)
        {
            (await admin.GetAsync($"/api/v1/pipelines/schema/{name}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    private static async Task<JsonElement> ValidateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync(Route, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Codes(JsonElement answer, string member) =>
        [.. answer.GetProperty(member).EnumerateArray().Select(p => p.GetProperty("code").GetString()!)];

    private static JsonObject Extends(string reference) => new()
    {
        ["version"] = 1,
        ["kind"] = PipelineDefinition.TherionProjectKind,
        ["extends"] = reference,
        ["inputs"] = new JsonObject { ["config"] = "thconfig" },
    };

    /// <summary>Everything a check could change: the rows of templates, links and builds, and the draft as it is stored.</summary>
    private async Task<string> StateAsync(string draft) =>
        await world.DbAsync(async db =>
        {
            var row = await db.PipelineTemplates.AsNoTracking().SingleAsync(t => t.Name == draft);
            return string.Join(
                "|",
                await db.PipelineTemplates.CountAsync(),
                await db.PipelineProjects.CountAsync(),
                await db.PipelineRuns.CountAsync(),
                row.State,
                row.ContentHash,
                row.UpdatedAt.ToUnixTimeMilliseconds(),
                row.PublishedAt?.ToUnixTimeMilliseconds());
        });

    private async Task<string> DraftAsync()
    {
        var name = $"local/try{Guid.NewGuid().ToString("N")[..6]}-{suffix}";
        var response = await world["admin"].Client.PostAsJsonAsync(Templates, new { name, document = PipelineTemplateRulesTests.Valid() });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return name;
    }

    private async Task<string> PublishedAsync()
    {
        var name = await DraftAsync();
        (await world["admin"].Client.PostAsync($"{Templates}/{name}/versions/1/publish", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return name;
    }
}
