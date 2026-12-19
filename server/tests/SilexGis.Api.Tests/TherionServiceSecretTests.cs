// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;

namespace SilexGis.Api.Tests;

/// <summary>
/// The secret the compiler service shares with the application: every route but the health check
/// refuses a caller without it, a path-mode call is refused by a service that has none, and a
/// service asked for path mode without one does not start. The projects are invented.
/// </summary>
public sealed class TherionServiceSecretTests
{
    private const string Config = "proba.thconfig";

    private static readonly (string, string)[] Project =
    [
        (Config, "source proba.th\nexport model -o \"out/proba.lox\"\n"),
        ("proba.th", "survey proba\nendsurvey\n"),
    ];

    private static readonly string Run = new('a', 32);

    /// <summary>Every route the service answers but its health check, with how a caller reaches it; and one it does not answer.</summary>
    public static TheoryData<string, string> Routes() => new()
    {
        { "GET", SurveyCompilerServiceProtocol.VersionPath },
        { "POST", $"{SurveyCompilerServiceProtocol.CompilePath}?config={Config}&sourceDateEpoch=1700000000" },
        { "POST", $"{SurveyCompilerServiceProtocol.CompilePathPath}?run={Run}&config={Config}&sourceDateEpoch=1700000000" },
        { "POST", $"{SurveyCompilerServiceProtocol.CompilePathEndPath}?run={Run}" },
        { "POST", "COMPILE-PATH/END?run=" + Run },
        { "GET", "no-such-route" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_request_without_the_secret_or_with_a_wrong_one_is_refused_before_anything_is_done(string method, string route)
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathModeSettings());

        foreach (var secret in new[] { null, "", "wrong", TherionServiceHarness.Secret + "x", TherionServiceHarness.Secret[..^1] })
        {
            using var client = service.Bare();
            if (secret is not null)
            {
                client.DefaultRequestHeaders.Add(SurveyCompilerServiceProtocol.SecretHeader, secret);
            }

            using var response = await SendAsync(client, method, route);

            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {route} with {secret ?? "no secret"}");
            (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.UnauthorizedCode);
        }

        compiler.Calls.ShouldBe(0);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task With_the_secret_the_service_answers_as_it_did_before()
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);
        using var client = service.Client();

        using var version = await client.GetAsync(SurveyCompilerServiceProtocol.VersionPath);
        version.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var compiled = await SendAsync(client, "POST", $"{SurveyCompilerServiceProtocol.CompilePath}?config={Config}&sourceDateEpoch=1700000000");
        compiled.StatusCode.ShouldBe(HttpStatusCode.OK);
        compiler.Calls.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_health_check_answers_without_the_secret_and_says_nothing(bool secretSet)
    {
        await using var service = await TherionServiceHarness.StartAsync(
            new FakeSurveyCompiler(), secretSet ? null : new Dictionary<string, string?> { ["SurveyCompiler:ServiceSecret"] = null });
        using var client = service.Bare();

        using var response = await client.GetAsync(SurveyCompilerServiceProtocol.HealthPath);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_a_secret_a_project_sent_as_a_tar_is_still_compiled_with_a_warning_and_path_mode_calls_are_refused()
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(
            compiler, new Dictionary<string, string?> { ["SurveyCompiler:ServiceSecret"] = null });
        using var client = service.Bare();

        service.Warnings().ShouldContain(w => w.Contains("No shared secret is set", StringComparison.Ordinal));

        using var compiled = await SendAsync(client, "POST", $"{SurveyCompilerServiceProtocol.CompilePath}?config={Config}&sourceDateEpoch=1700000000");
        compiled.StatusCode.ShouldBe(HttpStatusCode.OK);
        compiler.Calls.ShouldBe(1);

        foreach (var route in new[]
        {
            $"{SurveyCompilerServiceProtocol.CompilePathPath}?run={Run}&config={Config}&sourceDateEpoch=1700000000",
            $"{SurveyCompilerServiceProtocol.CompilePathEndPath}?run={Run}",
        })
        {
            using var refused = await SendAsync(client, "POST", route);
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, route);
            (await CodeAsync(refused)).ShouldBe(SurveyCompilerServiceProtocol.UnauthorizedCode);
        }

        compiler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task With_a_secret_no_start_up_warning_about_it_is_given()
    {
        await using var service = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler());

        service.Warnings().ShouldNotContain(w => w.Contains("shared secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Asked_for_path_mode_without_a_secret_the_service_does_not_start(string? secret)
    {
        var work = Path.Combine(TestScratch.Root, $"silexgis-test-therionservice-{Guid.NewGuid():N}");
        try
        {
            var settings = new Dictionary<string, string?>(PathModeSettings()) { ["SurveyCompiler:ServiceSecret"] = secret };

            var refused = await Should.ThrowAsync<ServiceStartRefusedException>(
                TherionServiceHarness.StartAsync(new FakeSurveyCompiler(), settings, work));

            refused.Message.ShouldContain("SILEXGIS__SurveyCompiler__ServiceSecret");
        }
        finally
        {
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }

    [Fact]
    public void The_secret_matches_only_itself()
    {
        const string secret = "0123456789abcdef0123456789abcdef";

        SurveyCompilerServiceProtocol.SecretMatches(secret, secret).ShouldBeTrue();
        SurveyCompilerServiceProtocol.SecretMatches(new string(secret.ToCharArray()), secret).ShouldBeTrue();
        SurveyCompilerServiceProtocol.SecretMatches(secret.ToUpperInvariant(), secret).ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches(secret[..^1], secret).ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches(secret + "0", secret).ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches("", secret).ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches(null, secret).ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches("", "").ShouldBeFalse();
        SurveyCompilerServiceProtocol.SecretMatches(null, "").ShouldBeFalse();
    }

    private static IReadOnlyDictionary<string, string?> PathModeSettings() => new Dictionary<string, string?>
    {
        ["TherionService:PathMode"] = "true",
        ["TherionService:EndLeftoverProcesses"] = "true",
    };

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string route)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (method == "POST" && route.StartsWith(SurveyCompilerServiceProtocol.CompilePath + "?", StringComparison.Ordinal))
        {
            request.Content = new ByteArrayContent(TherionServiceHarness.Tar(Project));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(SurveyProjectTar.MediaType);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
