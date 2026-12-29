// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An installation with one cave, a linked repository that holds the invented project of
/// <see cref="JoinSurveys"/>, and an upload of the invented survey to join to it. Every join goes
/// through the routes and the queued jobs an installation uses.
/// </summary>
internal sealed class JoinWorld : IAsyncDisposable
{
    public const string Route = "/api/v1/pipeline-joins";

    private JoinWorld(PipelineRightsWorld rights) => Rights = rights;

    public PipelineRightsWorld Rights { get; }

    public TestGitRepository Repository { get; private set; } = null!;

    public string Commit { get; private set; } = null!;

    public Guid CaveId { get; private set; }

    public Guid LinkId { get; private set; }

    public Guid UploadId { get; private set; }

    public HttpClient Owner => Rights["owner"].Client;

    public static async Task<JoinWorld> CreateAsync(
        string connectionString,
        FakeSurveyCompiler? compiler = null,
        bool locationProtected = false,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configure = null,
        IReadOnlyDictionary<string, string>? project = null,
        string survey = JoinSurveys.New,
        bool compiled = false)
    {
        var world = new JoinWorld(await PipelineRightsWorld.CreateAsync(connectionString, compiler: compiler, configure: configure, settings: settings));
        world.Repository = TestGitRepository.Create(world.Rights.FilesRoot);
        world.Commit = world.Repository.Commit([.. (project ?? JoinSurveys.Project()).Select(f => (f.Key, f.Value))]);
        world.CaveId = await world.Rights.CreateCaveAsync(locationProtected: locationProtected);
        world.LinkId = (await world.Rights.LinkAsync(world.CaveId, world.Repository.Url)).GetProperty("id").GetGuid();
        world.UploadId = await world.UploadAsync(world.CaveId, survey, compiled: compiled);
        return world;
    }

    /// <summary>Sends a survey to the cave as a device does. It is compiled only when asked.</summary>
    public async Task<Guid> UploadAsync(Guid caveId, string text = JoinSurveys.New, string by = "owner", bool compiled = false)
    {
        var client = Rights[by].Client;
        var files = new (string Name, string Role, byte[] Bytes)[]
        {
            ("branch.zip", "archive", await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "topodroid", "pestera_inventata.zip"))),
            ("branch.th", "therionSource", Encoding.UTF8.GetBytes(text)),
            ("branch-1p.th2", "therionSketch", Encoding.UTF8.GetBytes(JoinSurveys.NewDrawing)),
        };
        var opened = await client.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source = "topodroid",
            cave = new { id = caveId },
            surveyTitle = "Invented branch",
            surveyName = "branch",
            // The model and its log are all a comparison reads.
            pipeline = new { compile = compiled, outputs = new[] { "lox" } },
            files = files.Select(f => new { name = f.Name, size = f.Bytes.LongLength, role = f.Role }),
        });
        opened.StatusCode.ShouldBe(HttpStatusCode.Created, await opened.Content.ReadAsStringAsync());
        var id = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        foreach (var file in files)
        {
            var content = new ByteArrayContent(file.Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            (await client.PutAsync($"/api/v1/survey-uploads/{id}/files/{file.Name}", content)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var complete = await client.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
        complete.StatusCode.ShouldBe(HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        if (compiled)
        {
            var job = await Rights.DbAsync(db => db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline && j.Status == ProcessingJobStatus.Queued)
                .Select(j => j.Id)
                .SingleAsync());
            await QueuedJob.RunAsync(Rights.Factory.Services, job);
        }

        return id;
    }

    public Task<HttpResponseMessage> PostAsync(string by = "owner", Guid? uploadId = null, Guid? projectId = null) =>
        Rights[by].Client.PostAsJsonAsync(Route, new { uploadId = uploadId ?? UploadId, projectId = projectId ?? LinkId });

    /// <summary>Starts the join and reads both sides; answers its id.</summary>
    public async Task<Guid> PreparedAsync(string by = "owner", Guid? uploadId = null)
    {
        var started = await PostAsync(by, uploadId);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await RunJobsAsync();
        return id;
    }

    /// <summary>Runs the joins' queued jobs until none is left, as their worker does.</summary>
    public async Task RunJobsAsync()
    {
        for (var turn = 0; turn < 10; turn++)
        {
            var queued = await Rights.DbAsync(db => db.ProcessingJobs.AsNoTracking()
                .Where(j => (j.Kind == ProcessingJobKinds.PipelineJoinPrepare || j.Kind == ProcessingJobKinds.PipelineJoinCheck)
                    && j.Status == ProcessingJobStatus.Queued)
                .OrderBy(j => j.Id)
                .Select(j => j.Id)
                .ToListAsync());
            if (queued.Count == 0)
            {
                return;
            }

            foreach (var job in queued)
            {
                await QueuedJob.RunAsync(Rights.Factory.Services, job);
            }
        }
    }

    public async Task<JsonElement> GetAsync(Guid joinId, string by = "owner")
    {
        var response = await Rights[by].Client.GetAsync($"{Route}/{joinId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public Task<HttpResponseMessage> PutAsync(Guid joinId, int revision, JoinRequest request, string by = "owner") =>
        Rights[by].Client.PutAsJsonAsync($"{Route}/{joinId}/request", new { revision, request });

    /// <summary>Asks for the join, checks it and answers it.</summary>
    public async Task<JsonElement> CheckedAsync(Guid joinId, JoinRequest? request = null, string by = "owner")
    {
        var revision = (await GetAsync(joinId, by)).GetProperty("revision").GetInt32();
        var changed = await PutAsync(joinId, revision, request ?? JoinSurveys.Request(), by);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        await RunJobsAsync();
        return await GetAsync(joinId, by);
    }

    /// <summary>As if the repository was asked for this join long enough ago to be asked again.</summary>
    public Task AMinuteLaterAsync(Guid joinId) => Rights.DbAsync(db =>
        db.PipelineJoins.Where(j => j.Id == joinId).ExecuteUpdateAsync(s => s.SetProperty(j => j.PreparedAt, j => j.PreparedAt.AddMinutes(-2))));

    /// <summary>Starts the trial and carries it to its end; answers its build.</summary>
    public async Task<Guid> TriedAsync(Guid joinId)
    {
        var run = await TrialStartedAsync(joinId);
        await Rights.RunBuildAsync(run);
        return run;
    }

    /// <summary>Starts the trial and leaves its build waiting; answers its build.</summary>
    public async Task<Guid> TrialStartedAsync(Guid joinId, string by = "owner")
    {
        var started = await Rights[by].Client.PostAsync($"{Route}/{joinId}/trial", null);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        return (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetGuid();
    }

    public ValueTask DisposeAsync() => Rights.DisposeAsync();
}
