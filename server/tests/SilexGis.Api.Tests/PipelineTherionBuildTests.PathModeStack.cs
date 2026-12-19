// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

public sealed partial class PipelineTherionBuildTests
{
    /// <summary>The address of a running compile service that offers path mode, for the test below.</summary>
    public const string StackServiceVariable = "SILEXGIS_TEST_THERION_SERVICE_URL";

    /// <summary>The folder that service mounts as its work directory, as this machine sees it.</summary>
    public const string StackSharedVariable = "SILEXGIS_TEST_THERION_SHARED_DIR";

    /// <summary>The secret that service was started with.</summary>
    public const string StackSecretVariable = "SILEXGIS_TEST_THERION_SERVICE_SECRET";

    /// <summary>
    /// A repository's build on the application as it is wired for a compile service, against a real
    /// service started beside it (the compiler image, its work directory a folder this machine sees
    /// too): the compile goes through path mode — <c>/compile-path</c>, then <c>/compile-path/end</c>,
    /// never the archive route — and the run's place in the shared folder is gone afterwards. Skipped
    /// unless the variables name the service, its folder and its secret; the routes taken are written to the
    /// test's output.
    /// </summary>
    [Fact]
    public async Task A_repository_build_against_a_compile_service_in_path_mode_compiles_in_the_shared_folder()
    {
        var url = Environment.GetEnvironmentVariable(StackServiceVariable);
        var shared = Environment.GetEnvironmentVariable(StackSharedVariable);
        var secret = Environment.GetEnvironmentVariable(StackSecretVariable);
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(shared) || string.IsNullOrWhiteSpace(secret))
        {
            Assert.Skip($"Needs a running compile service ({StackServiceVariable}), its work directory ({StackSharedVariable}) and its secret ({StackSecretVariable}).");
        }

        var routes = new ConcurrentQueue<string>();
        using var stack = Factory(s =>
        {
            s.Configure<SurveyCompilerOptions>(o =>
            {
                o.Mode = SurveyCompilerOptions.ModeService;
                o.Url = url;
                o.SharedWorkDir = shared;
                o.ServiceSecret = secret;
            });
            s.AddHttpClient(ServiceSurveyCompiler.HttpClientName).AddHttpMessageHandler(() => new RouteRecorder(routes));
            s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler, ServiceSurveyCompiler>());
        });

        // A running server has heard from its compile service before a build: the status is asked
        // without waiting, so a compile right after a start goes the archive route.
        var service = stack.Services.GetRequiredService<ISurveyCompiler>().ShouldBeOfType<ServiceSurveyCompiler>();
        (await service.AskVersionAsync()).ShouldNotBeNull().PathMode.ShouldBe(true);
        service.PathModeInUse.ShouldBeTrue();

        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(stack);

        foreach (var route in routes)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"compile service route: {route}");
        }

        var compiled = (await StepsAsync(runId))["compile.main"];
        compiled.Status.ShouldBe(PipelineStatus.Succeeded, string.Join(", ", routes));
        routes.ShouldContain("POST /compile-path");
        routes.ShouldContain("POST /compile-path/end");
        routes.ShouldNotContain("POST /compile");
        (await RunsAsync(projectId)).ShouldHaveSingleItem().Status.ShouldBe(PipelineStatus.Succeeded);
        Directory.EnumerateFileSystemEntries(Path.Combine(shared, SurveyCompilerServiceProtocol.PathFolder)).ShouldBeEmpty();
    }

    /// <summary>Writes down the method and path of every request to the compile service.</summary>
    private sealed class RouteRecorder(ConcurrentQueue<string> routes) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            routes.Enqueue($"{request.Method} {request.RequestUri?.AbsolutePath}");
            return base.SendAsync(request, cancellationToken);
        }
    }
}
