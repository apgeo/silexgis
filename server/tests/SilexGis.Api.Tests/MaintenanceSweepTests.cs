// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The maintenance sweeps as the page an operator starts them from sees them: which there are and
/// how the last run of each went, and that a sweep of a kind already queued or running is not
/// started a second time — the refusal names the run under way instead.
/// </summary>
public sealed class MaintenanceSweepTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient admin = null!;
    private HttpClient editor = null!;

    public MaintenanceSweepTests(PostgresFixture postgres)
    {
        // No background worker: a queued sweep stays queued until a test says otherwise.
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"msw-adm-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"msw-ed-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"msw-adm-{suffix}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"msw-ed-{suffix}@t.local");
    }

    [Fact]
    public async Task The_sweeps_and_their_last_runs_are_read_with_the_right_to_read_jobs()
    {
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/jobs/sweeps")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await editor.GetAsync("/api/v1/jobs/sweeps")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var before = await SweepsAsync();
        before.Select(s => s.GetProperty("kind").GetString()).ShouldBe(
            // This host runs no karstnet worker, so its sweep is not offered.
            ProcessingJobKinds.OperatorSweeps.Where(k => k != ProcessingJobKinds.KarstReferenceBackfill));
        LatestOf(before, ProcessingJobKinds.PhotoGeoBackfill).ValueKind.ShouldBe(JsonValueKind.Null);

        var started = await StartAsync("photo-geo-backfill");
        started.StatusCode.ShouldBe(HttpStatusCode.OK, await started.Content.ReadAsStringAsync());
        var jobId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var latest = LatestOf(await SweepsAsync(), ProcessingJobKinds.PhotoGeoBackfill);
        latest.GetProperty("id").GetInt64().ShouldBe(jobId);
        latest.GetProperty("status").GetString().ShouldBe("queued");

        // A job of another kind is not taken for a sweep's.
        await AddJobAsync(ProcessingJobKinds.TextExtraction, ProcessingJobStatus.Queued);
        LatestOf(await SweepsAsync(), ProcessingJobKinds.TextExtractionBackfill).ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_sweep_already_queued_or_running_is_not_started_again_and_the_refusal_names_it()
    {
        var first = await StartAsync("survey-reading-backfill");
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        await ShouldBeRefusedAsync("survey-reading-backfill", firstId);

        // Running is under way as much as queued is.
        await SetStatusAsync(firstId, ProcessingJobStatus.Running);
        await ShouldBeRefusedAsync("survey-reading-backfill", firstId);

        // Another kind is not held up by it.
        (await StartAsync("survey-leg-dates-backfill")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Once it has ended, the sweep may be started again, and the list follows the new run.
        await SetStatusAsync(firstId, ProcessingJobStatus.Succeeded);
        var again = await StartAsync("survey-reading-backfill");
        again.StatusCode.ShouldBe(HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        var againId = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        againId.ShouldNotBe(firstId);
        LatestOf(await SweepsAsync(), ProcessingJobKinds.SurveyReadingBackfill).GetProperty("id").GetInt64().ShouldBe(againId);

        // Still the right to run jobs first: a caller without it learns nothing about the run.
        (await editor.PostAsync("/api/v1/jobs/survey-reading-backfill", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Two_starts_arriving_together_queue_one_sweep()
    {
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => StartAsync("document-conversion-backfill")));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(3);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.ProcessingJobs.CountAsync(j => j.Kind == ProcessingJobKinds.DocumentConversionBackfill)).ShouldBe(1);
    }

    private async Task ShouldBeRefusedAsync(string route, long underWay)
    {
        var refused = await StartAsync(route);
        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
        var problem = JsonDocument.Parse(body).RootElement;
        problem.GetProperty("code").GetString().ShouldBe("job.sweep_in_progress");
        problem.GetProperty("jobId").GetInt64().ShouldBe(underWay);
    }

    private Task<HttpResponseMessage> StartAsync(string route) =>
        admin.PostAsync($"/api/v1/jobs/{route}", null);

    private async Task<List<JsonElement>> SweepsAsync()
    {
        var response = await admin.GetAsync("/api/v1/jobs/sweeps");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
    }

    private static JsonElement LatestOf(List<JsonElement> sweeps, string kind) =>
        sweeps.Single(s => s.GetProperty("kind").GetString() == kind).GetProperty("latest");

    private async Task SetStatusAsync(long jobId, ProcessingJobStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.ProcessingJobs.Where(j => j.Id == jobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, status));
    }

    private async Task AddJobAsync(string kind, ProcessingJobStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.ProcessingJobs.Add(new ProcessingJob { Kind = kind, Status = status });
        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        admin?.Dispose();
        editor?.Dispose();
        factory.Dispose();
    }
}
