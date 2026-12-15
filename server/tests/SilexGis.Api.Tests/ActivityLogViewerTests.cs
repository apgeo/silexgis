// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Activity;

namespace SilexGis.Api.Tests;

/// <summary>
/// The administrators' view of the activity log: an act is found by its person, by the reference
/// an error page gives, by kind and by outcome; counted by any of the groupings; its change set
/// opens what it changed; and nobody but an administrator may read any of it.
/// </summary>
public sealed class ActivityLogViewerTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/activity";

    private readonly SilexGisApiFactory factory;
    private HttpClient admin = null!;
    private HttpClient editor = null!;
    private Guid adminId;

    public ActivityLogViewerTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Full" });

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"viewer-adm-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"viewer-ed-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"viewer-adm-{suffix}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"viewer-ed-{suffix}@t.local");
    }

    [Fact]
    public async Task An_act_is_found_by_its_person_its_reference_its_kind_and_its_outcome()
    {
        var trace = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/cavers"))
        {
            request.Headers.Add("traceparent", $"00-{trace}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}-01");
            request.Content = JsonContent.Create(new { fullName = $"Viewer {Guid.NewGuid():N}" });
            (await admin.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        await FlushAsync();

        var mine = await PageAsync($"{Route}?user={adminId}&kind=action");
        var act = mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("operation").GetString() == "caverCreate");
        act.GetProperty("traceId").GetString().ShouldBe(trace);
        act.GetProperty("userId").GetGuid().ShouldBe(adminId);
        act.GetProperty("userName").GetString().ShouldNotBeNullOrEmpty();
        act.GetProperty("context").GetProperty("client").GetString().ShouldBe("web");

        var byReference = await PageAsync($"{Route}?reference={trace[..8]}");
        byReference.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetInt64()
            .ShouldBe(act.GetProperty("id").GetInt64());
        (await PageAsync($"{Route}?user={adminId}&outcome=refused")).GetProperty("totalItems").GetInt32().ShouldBe(0);

        var changeSet = act.GetProperty("changeSetId").GetGuid();
        var changes = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/audit?changeSetId={changeSet}");
        changes.GetProperty("items").EnumerateArray().ShouldContain(r => r.GetProperty("entityType").GetString() == "Caver");
    }

    [Theory]
    [InlineData("user")]
    [InlineData("kind")]
    [InlineData("operation")]
    [InlineData("day")]
    [InlineData("target")]
    [InlineData("client")]
    public async Task Acts_are_counted_by_each_grouping(string by)
    {
        using (var created = await admin.PostAsJsonAsync("/api/v1/cavers", new { fullName = $"Count {Guid.NewGuid():N}" }))
        {
            created.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        await FlushAsync();
        using var response = await admin.GetAsync($"{Route}/summary?by={by}&user={adminId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var groups = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        groups.ShouldNotBeEmpty();
        groups.Sum(g => g.GetProperty("count").GetInt32()).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Only_an_administrator_reads_the_log_and_a_filter_it_cannot_read_is_refused()
    {
        (await editor.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.GetAsync($"{Route}/summary?by=kind")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await admin.GetAsync($"{Route}?kind=nonsense")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync($"{Route}?reference=zz")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Every_account_reads_its_own_acts_and_nobody_elses()
    {
        using (var created = await admin.PostAsJsonAsync("/api/v1/cavers", new { fullName = $"Own {Guid.NewGuid():N}" }))
        {
            created.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        // The editor's own act: a refusal, which the Full profile keeps.
        (await editor.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await FlushAsync();

        var own = await editor.GetFromJsonAsync<JsonElement>("/api/v1/me/activity");
        var items = own.GetProperty("items").EnumerateArray().ToList();
        items.ShouldContain(i => i.GetProperty("kind").GetString() == "refused" && i.GetProperty("operation").GetString() == "activityLogList");
        items.ShouldAllBe(i => i.GetProperty("userId").GetGuid() != adminId);
        items.ShouldNotContain(i => i.GetProperty("operation").GetString() == "caverCreate");

        var refusedOnly = await editor.GetFromJsonAsync<JsonElement>("/api/v1/me/activity?kind=refused");
        refusedOnly.GetProperty("items").EnumerateArray().ShouldAllBe(i => i.GetProperty("kind").GetString() == "refused");
        (await editor.GetAsync("/api/v1/me/activity?kind=nonsense")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await factory.CreateClient().GetAsync("/api/v1/me/activity")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    private Task FlushAsync() =>
        factory.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));

    private async Task<JsonElement> PageAsync(string url)
    {
        using var response = await admin.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
