// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Settings;

namespace SilexGis.Api.Tests;

/// <summary>
/// The space and count limits of repository builds, on the administrators' settings page: each one
/// starts from the deployment's value, or the shipped default where the deployment names none; an
/// administrator's save replaces them and is what the builds then read; a value outside its range is
/// refused and changes nothing; and nobody but an administrator may save them.
/// </summary>
public sealed class AdminSettingsRepositoryBuildLimitsTests : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/settings/repository-build-limits";
    private const long GiB = 1024L * 1024 * 1024;

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;
    private HttpClient editor = null!;

    // One limit set by the deployment, the others left to the shipped defaults.
    public AdminSettingsRepositoryBuildLimitsTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["Pipeline:KeepRuns"] = "7" });

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"rbl-admin-{marker}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"rbl-editor-{marker}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"rbl-admin-{marker}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"rbl-editor-{marker}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        factory.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<JsonElement> LimitsAsync() =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings")).GetProperty("repositoryBuildLimits");

    private async Task<RepositoryBuildLimitSettings> ReadByBuildsAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        settings.Forget(AppSettingSections.RepositoryBuildLimits);
        return await settings.GetRepositoryBuildLimitsAsync();
    }

    [Fact]
    public async Task The_limits_start_from_the_deployment_and_the_shipped_defaults_and_a_save_is_what_builds_read()
    {
        var shown = await LimitsAsync();
        shown.GetProperty("keepRuns").GetInt32().ShouldBe(7);
        shown.GetProperty("keepNewestRuns").GetInt32().ShouldBe(3);
        shown.GetProperty("projectStoreMaxBytes").GetInt64().ShouldBe(5 * GiB);
        shown.GetProperty("storeMaxBytes").GetInt64().ShouldBe(20 * GiB);

        var saved = await admin.PutAsJsonAsync(Route, new
        {
            keepRuns = 12,
            keepNewestRuns = 5,
            projectStoreMaxBytes = 2 * GiB,
            storeMaxBytes = 0L,
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var answered = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("repositoryBuildLimits");
        answered.GetProperty("keepRuns").GetInt32().ShouldBe(12);
        answered.GetProperty("storeMaxBytes").GetInt64().ShouldBe(0);

        var read = await ReadByBuildsAsync();
        read.EffectiveKeepRuns.ShouldBe(12);
        read.EffectiveKeepNewestRuns.ShouldBe(5);
        read.EffectiveProjectStoreMaxBytes.ShouldBe(2 * GiB);
        read.EffectiveStoreMaxBytes.ShouldBeNull("zero is no limit for all repositories together");
    }

    public static TheoryData<string, int, int, long, long> Refused => new()
    {
        { "keepNewestRuns", 10, 0, 5 * GiB, 20 * GiB },
        { "keepNewestRuns", 30, 21, 5 * GiB, 20 * GiB },
        { "keepRuns", 2, 3, 5 * GiB, 20 * GiB },
        { "keepRuns", 1001, 3, 5 * GiB, 20 * GiB },
        { "projectStoreMaxBytes", 50, 3, 1024, 20 * GiB },
        { "projectStoreMaxBytes", 50, 3, -1, 20 * GiB },
        { "storeMaxBytes", 50, 3, 5 * GiB, 101L * 1024 * GiB },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_value_outside_its_range_is_refused_naming_it_and_changes_nothing(
        string member, int keepRuns, int keepNewestRuns, long projectStoreMaxBytes, long storeMaxBytes)
    {
        var before = await LimitsAsync();

        var refused = await admin.PutAsJsonAsync(Route, new { keepRuns, keepNewestRuns, projectStoreMaxBytes, storeMaxBytes });
        var text = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        using var problem = JsonDocument.Parse(text);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
        problem.RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name.ToLowerInvariant())
            .ShouldContain(member.ToLowerInvariant(), text);

        (await LimitsAsync()).GetRawText().ShouldBe(before.GetRawText());
    }

    [Fact]
    public async Task Only_an_administrator_may_save_the_limits()
    {
        var body = new { keepRuns = 9, keepNewestRuns = 2, projectStoreMaxBytes = GiB, storeMaxBytes = 4 * GiB };
        using (var anonymous = factory.CreateClient())
        {
            (await anonymous.PutAsJsonAsync(Route, body)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await editor.PutAsJsonAsync(Route, body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LimitsAsync()).GetProperty("keepRuns").GetInt32().ShouldNotBe(9);
    }
}
