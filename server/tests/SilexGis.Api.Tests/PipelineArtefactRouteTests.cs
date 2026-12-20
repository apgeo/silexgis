// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The files a repository's build made, listed and downloaded: who is given which, what a caller
/// who may not place the cave is told, how a file is handed over, and the tokens that open nothing
/// here.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project, built through the
/// routes and compiled by a stand-in compiler. Nothing here is a real cave.
/// </remarks>
public sealed class PipelineArtefactRouteTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig =
        "encoding utf-8\nsource cave.th\nlayout local\n  scale 1 500\nendlayout\nexport map -o cave.pdf -layout local\n";

    private const string InventedSurvey =
        "encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n    2 3 8.5 90 -5\n  endcentreline\nendsurvey\n";

    /// <summary>A pipeline file that asks for a drawing as SVG beside the model.</summary>
    private const string SvgPipelineFile = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: thconfig
            outputs:
              - 3d
              - plan-svg

        """;

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipeart-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly FakeSurveyCompiler compiler = new();
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private long caveTypeId;

    public PipelineArtefactRouteTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = Host(enabled: true);
    }

    private SilexGisApiFactory Host(bool enabled) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = enabled ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
        },
        s =>
        {
            JobWorkers.RemoveFrom(s);
            foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                s.Remove(scheduler);
            }

            s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler));
            s.AddSingleton(new PipelineStepObserver { FenceSettle = TimeSpan.Zero, FencePoll = TimeSpan.FromMilliseconds(100) });
        });

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-art-own-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-art-read-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-art-own-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"pipe-art-read-{suffix}@t.local");
        await using var scope = factory.Services.CreateAsyncScope();
        caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Fact]
    public async Task One_who_may_change_the_cave_is_given_every_file_ordered_by_step_port_and_name()
    {
        var runId = await BuiltAsync(CaveAudience.Members);

        var files = await ListAsync(owner, runId);

        files.Select(f => f.GetProperty("kind").GetString()).Distinct().ShouldBe(
            [ArtefactKinds.GitSnapshot, ArtefactKinds.TherionInputs, ArtefactKinds.TherionConfig, ArtefactKinds.TherionLog, ArtefactKinds.TherionOutput],
            ignoreOrder: true);
        files.ShouldAllBe(f => f.GetProperty("available").GetBoolean());
        files.ShouldAllBe(f => f.GetProperty("sizeBytes").GetInt64() > 0);

        // By the step's place in the build: the fetch's snapshot first, the compile's files after it.
        files[0].GetProperty("stepId").GetString().ShouldBe("fetch");
        var steps = files.Select(f => f.GetProperty("stepId").GetString()).ToList();
        steps.IndexOf("compile.main").ShouldBeGreaterThan(steps.LastIndexOf("inputs.main"));
        var compiled = files.Where(f => f.GetProperty("stepId").GetString() == "compile.main")
            .Select(f => (Port: f.GetProperty("port").GetString()!, Path: f.GetProperty("path").GetString()!)).ToList();
        compiled.ShouldBe([.. compiled.OrderBy(c => c.Port, StringComparer.Ordinal).ThenBy(c => c.Path, StringComparer.Ordinal)]);

        // A name the build chose, never a place on the server; the download's name is its last segment.
        foreach (var file in files)
        {
            var path = file.GetProperty("path").GetString()!;
            path.ShouldNotStartWith("/");
            path.ShouldNotContain(filesRoot);
            file.GetProperty("fileName").GetString().ShouldBe(path[(path.LastIndexOf('/') + 1)..]);
        }
    }

    [Fact]
    public async Task A_reader_is_given_the_outputs_alone_and_is_forbidden_every_other_file()
    {
        var runId = await BuiltAsync(CaveAudience.Members, pipelineFile: SvgPipelineFile);
        var all = await ListAsync(owner, runId);

        var given = await ListAsync(reader, runId);

        given.ShouldNotBeEmpty();
        given.ShouldAllBe(f => f.GetProperty("kind").GetString() == ArtefactKinds.TherionOutput);
        given.Count.ShouldBe(all.Count(f => f.GetProperty("kind").GetString() == ArtefactKinds.TherionOutput));

        foreach (var output in given)
        {
            var response = await reader.GetAsync(DownloadUrl(runId, output));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        foreach (var kind in new[] { ArtefactKinds.GitSnapshot, ArtefactKinds.TherionConfig, ArtefactKinds.TherionLog, ArtefactKinds.TherionInputs, ArtefactKinds.PipelineFile })
        {
            var file = all.First(f => f.GetProperty("kind").GetString() == kind);
            var response = await reader.GetAsync(DownloadUrl(runId, file));
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, kind);
            (await CodeAsync(response)).ShouldBe("acl.forbidden", kind);
            (await owner.GetAsync(DownloadUrl(runId, file))).StatusCode.ShouldBe(HttpStatusCode.OK, kind);
        }
    }

    [Fact]
    public async Task A_reader_who_may_not_place_the_cave_is_told_there_is_no_such_build_on_both_routes()
    {
        var shut = await BuiltAsync(CaveAudience.Members, locationProtected: true);
        var open = await BuiltAsync(CaveAudience.Members);
        var shutFiles = await ListAsync(owner, shut);

        var list = await reader.GetAsync($"/api/v1/pipeline-runs/{shut}/artefacts");
        list.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(list)).ShouldBe("pipeline_run.not_found");

        // An output carries the cave's passages over a grid, and every other file names fixed points:
        // neither is handed over, and neither is told apart from a file that is not there.
        foreach (var kind in new[] { ArtefactKinds.TherionOutput, ArtefactKinds.TherionConfig })
        {
            var response = await reader.GetAsync(DownloadUrl(shut, shutFiles.First(f => f.GetProperty("kind").GetString() == kind)));
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, kind);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }

        // Holding the file's tag changes nothing: a build the reader may not see answers no 304 that
        // would confirm the file and its content.
        var output = shutFiles.First(f => f.GetProperty("kind").GetString() == ArtefactKinds.TherionOutput);
        using (var conditional = new HttpRequestMessage(HttpMethod.Get, DownloadUrl(shut, output)))
        {
            conditional.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{output.GetProperty("sha256").GetString()}\""));
            var response = await reader.SendAsync(conditional);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }

        // The control: the same reader, a cave whose position is not protected.
        (await reader.GetAsync($"/api/v1/pipeline-runs/{open}/artefacts")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var opened = (await ListAsync(reader, open)).First();
        (await reader.GetAsync(DownloadUrl(open, opened))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetAsync(DownloadUrl(shut, shutFiles.First()))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task One_who_may_not_read_the_cave_is_told_there_is_no_such_build_and_never_that_a_file_is_forbidden()
    {
        var runId = await BuiltAsync(CaveAudience.Owner);
        var files = await ListAsync(owner, runId);

        (await reader.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var kind in new[] { ArtefactKinds.TherionOutput, ArtefactKinds.GitSnapshot, ArtefactKinds.TherionLog })
        {
            var response = await reader.GetAsync(DownloadUrl(runId, files.First(f => f.GetProperty("kind").GetString() == kind)));
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, kind);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }
    }

    [Fact]
    public async Task A_file_is_handed_over_as_bytes_to_save_and_never_to_show_an_svg_included()
    {
        var runId = await BuiltAsync(CaveAudience.Members, pipelineFile: SvgPipelineFile);
        var files = await ListAsync(owner, runId);
        var svg = files.Single(f => f.GetProperty("fileName").GetString()!.EndsWith(".svg", StringComparison.Ordinal));

        foreach (var file in new[] { svg, files.First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot) })
        {
            var response = await owner.GetAsync(DownloadUrl(runId, file));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("application/octet-stream");
            response.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
            response.Content.Headers.ContentDisposition.FileNameStar.ShouldBe(file.GetProperty("fileName").GetString());
            response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
            response.Headers.CacheControl!.Private.ShouldBeTrue();
            response.Headers.CacheControl.NoStore.ShouldBeTrue();
            response.Headers.ETag!.Tag.ShouldBe($"\"{file.GetProperty("sha256").GetString()}\"");
            var bytes = await response.Content.ReadAsByteArrayAsync();
            bytes.LongLength.ShouldBe(file.GetProperty("sizeBytes").GetInt64());
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)).ShouldBe(file.GetProperty("sha256").GetString());
        }
    }

    [Fact]
    public async Task A_range_is_answered_in_part()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot);
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl(runId, file));
        request.Headers.Range = new RangeHeaderValue(0, 9);

        var response = await owner.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        (await response.Content.ReadAsByteArrayAsync()).Length.ShouldBe(10);
        response.Content.Headers.ContentRange!.Length.ShouldBe(file.GetProperty("sizeBytes").GetInt64());
    }

    [Fact]
    public async Task A_range_that_starts_past_the_end_is_not_satisfiable()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot);
        var size = file.GetProperty("sizeBytes").GetInt64();
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl(runId, file));
        request.Headers.Range = new RangeHeaderValue(size, null);

        var response = await owner.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestedRangeNotSatisfiable);
        response.Content.Headers.ContentRange!.Length.ShouldBe(size);
    }

    [Fact]
    public async Task A_file_named_with_line_breaks_quotes_backslashes_or_direction_marks_is_downloaded_under_a_plain_name()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.TherionOutput);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var id = file.GetProperty("id").GetGuid();
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineArtefacts
                .Where(a => a.Id == id)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.Path, "files/sub\\pl\"an\r\nX-Injected: 1\u202Efdp.exe"));
        }

        var listed = (await ListAsync(owner, runId)).Single(f => f.GetProperty("id").GetGuid() == file.GetProperty("id").GetGuid());
        listed.GetProperty("fileName").GetString().ShouldBe("pl_an__X-Injected: 1_fdp.exe");

        var response = await owner.GetAsync(DownloadUrl(runId, file));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.Contains("X-Injected").ShouldBeFalse();
        response.Content.Headers.ContentDisposition!.FileNameStar.ShouldBe("pl_an__X-Injected: 1_fdp.exe");
    }

    [Fact]
    public async Task A_stored_file_cut_short_is_listed_as_unavailable_and_not_served_under_its_tag()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot);
        var blob = factory.Services.GetRequiredService<PipelineArtefactStore>().BlobPath(file.GetProperty("sha256").GetString()!);
        var whole = await File.ReadAllBytesAsync(blob);
        await File.WriteAllBytesAsync(blob, whole[..(whole.Length / 2)]);
        try
        {
            var response = await owner.GetAsync(DownloadUrl(runId, file));
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_artefact.not_found");
            response.Headers.ETag.ShouldBeNull();
            (await ListAsync(owner, runId)).Single(f => f.GetProperty("id").GetGuid() == file.GetProperty("id").GetGuid())
                .GetProperty("available").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            await File.WriteAllBytesAsync(blob, whole);
        }
    }

    [Fact]
    public async Task A_row_naming_no_stored_file_s_name_is_unavailable_and_not_found_and_the_list_still_answers()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot);
        var id = file.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineArtefacts
                .Where(a => a.Id == id)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.Sha256, "../" + new string('A', 61)));
        }

        var listed = await ListAsync(owner, runId);
        listed.Single(f => f.GetProperty("id").GetGuid() == id).GetProperty("available").GetBoolean().ShouldBeFalse();
        listed.Where(f => f.GetProperty("id").GetGuid() != id).ShouldAllBe(f => f.GetProperty("available").GetBoolean());

        var response = await owner.GetAsync(DownloadUrl(runId, file));
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(response)).ShouldBe("pipeline_artefact.not_found");
    }

    [Fact]
    public async Task A_file_of_another_build_and_a_file_that_is_not_there_are_not_found()
    {
        var first = await BuiltAsync(CaveAudience.Members);
        var second = await BuiltAsync(CaveAudience.Members);
        var ofSecond = (await ListAsync(owner, second)).First();

        var crossed = await owner.GetAsync(DownloadUrl(first, ofSecond));
        crossed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(crossed)).ShouldBe("pipeline_artefact.not_found");

        var invented = await owner.GetAsync($"/api/v1/pipeline-runs/{first}/artefacts/{Guid.NewGuid()}");
        invented.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(invented)).ShouldBe("pipeline_artefact.not_found");

        var noRun = await owner.GetAsync($"/api/v1/pipeline-runs/{Guid.NewGuid()}/artefacts");
        noRun.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(noRun)).ShouldBe("pipeline_run.not_found");
    }

    [Fact]
    public async Task A_file_whose_stored_content_is_gone_is_listed_as_unavailable_and_not_found()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.GitSnapshot);
        var blob = factory.Services.GetRequiredService<PipelineArtefactStore>().BlobPath(file.GetProperty("sha256").GetString()!);
        var aside = blob + ".aside";
        File.Move(blob, aside);
        try
        {
            var response = await owner.GetAsync(DownloadUrl(runId, file));
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_artefact.not_found");
            (await ListAsync(owner, runId)).Single(f => f.GetProperty("id").GetGuid() == file.GetProperty("id").GetGuid())
                .GetProperty("available").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            File.Move(aside, blob);
        }
    }

    [Fact]
    public async Task No_token_but_the_account_s_own_opens_a_file()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First(f => f.GetProperty("kind").GetString() == ArtefactKinds.TherionOutput);
        var url = DownloadUrl(runId, file);

        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // A personal access key is for a field device's own routes, and this is none of them: the key
        // is known, so the answer is that it does not open the route, not that nobody signed in.
        var key = await AuthHelper.CreateAccessKeyAsync(owner, $"phone-{suffix}");
        using var device = AuthHelper.AccessKeyClient(factory, key);
        foreach (var refused in new[] { url, $"/api/v1/pipeline-runs/{runId}/artefacts" })
        {
            var answer = await device.GetAsync(refused);
            var body = await answer.Content.ReadAsStringAsync();
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
            JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("auth.access_key_not_accepted");
        }

        // The public link of a survey version of the cave — as a publication of the build's release
        // makes one — opens that version's page, and nothing here.
        var uploadId = await VersionOfTheCaveAsync(runId);
        var minted = await owner.PostAsync($"/api/v1/survey-uploads/{uploadId}/public-link", null);
        minted.StatusCode.ShouldBe(HttpStatusCode.Created, await minted.Content.ReadAsStringAsync());
        var page = (await minted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
        var token = page[(page.LastIndexOf('/') + 1)..];
        (await anonymous.GetAsync($"{url}?token={Uri.EscapeDataString(token)}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var bearer = new HttpRequestMessage(HttpMethod.Get, url);
        bearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await anonymous.SendAsync(bearer)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task With_builds_switched_off_both_routes_are_not_found()
    {
        var runId = await BuiltAsync(CaveAudience.Members);
        var file = (await ListAsync(owner, runId)).First();
        using var off = Host(enabled: false);
        using var client = await AuthHelper.BearerClientAsync(off, $"pipe-art-own-{suffix}@t.local");

        foreach (var url in new[] { $"/api/v1/pipeline-runs/{runId}/artefacts", DownloadUrl(runId, file) })
        {
            var response = await client.GetAsync(url);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline.disabled");
        }
    }

    private static string DownloadUrl(Guid runId, JsonElement file) =>
        $"/api/v1/pipeline-runs/{runId}/artefacts/{file.GetProperty("id").GetGuid()}";

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, Guid runId)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return [.. JsonDocument.Parse(body).RootElement.Clone().EnumerateArray()];
    }

    /// <summary>Who of the test's two accounts may read the cave: both, or its owner alone.</summary>
    private enum CaveAudience
    {
        Members,
        Owner,
    }

    /// <summary>A repository linked to a new cave, built once to the end; the build's id.</summary>
    /// <summary>A succeeded survey version of the build's cave, with its survey and the batch it came in, made by the cave's owner.</summary>
    private async Task<Guid> VersionOfTheCaveAsync(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var link = await db.PipelineRuns.AsNoTracking().Where(r => r.Id == runId)
            .Join(db.PipelineProjects.AsNoTracking(), r => r.PipelineProjectId, p => p.Id, (_, p) => new { p.CaveFeatureId, p.OwnerUserId })
            .SingleAsync();
        var survey = new CaveSurvey { CaveFeatureId = link.CaveFeatureId, Title = "Invented survey", Source = SurveyOrigin.Therion };
        db.CaveSurveys.Add(survey);
        var batch = new UploadBatch { StartedByUserId = link.OwnerUserId, Source = UploadSource.Interactive, Label = "invented publication" };
        db.UploadBatches.Add(batch);
        var upload = new SurveyUpload
        {
            CaveFeatureId = link.CaveFeatureId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            SurveyTitle = "Invented survey",
            VersionAt = DateTimeOffset.UtcNow,
            RequestedBy = link.OwnerUserId,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            Status = SurveyUploadStatus.Succeeded,
        };
        db.SurveyUploads.Add(upload);
        await db.SaveChangesAsync();
        return upload.Id;
    }

    private async Task<Guid> BuiltAsync(CaveAudience audience, bool locationProtected = false, string? pipelineFile = null)
    {
        var repository = TestGitRepository.Create(filesRoot);
        if (pipelineFile is null)
        {
            repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        }
        else
        {
            repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey), (PipelineDefinition.FileName, pipelineFile));
        }

        var caveId = await CreateCaveAsync(audience, locationProtected);
        var link = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = repository.Url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document(),
            watching = false,
        });
        link.StatusCode.ShouldBe(HttpStatusCode.Created, await link.Content.ReadAsStringAsync());
        var projectId = (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var build = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        build.StatusCode.ShouldBe(HttpStatusCode.Accepted, await build.Content.ReadAsStringAsync());
        var runId = (await build.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await DrainAsync();
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}")).GetProperty("status").GetString().ShouldBe("succeeded");
        return runId;
    }

    /// <summary>Turns the pipeline lane until no step is ready, making a put-back step due at once.</summary>
    private async Task DrainAsync()
    {
        var lane = new QueuePipeline.LaneWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), factory.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 40; turn++)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
                    .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                    .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null));
            }

            if (!await lane.TurnAsync(CancellationToken.None))
            {
                return;
            }
        }
    }

    private async Task<Guid> CreateCaveAsync(CaveAudience audience, bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Artefact Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = audience == CaveAudience.Members ? "authenticated" : "private",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
