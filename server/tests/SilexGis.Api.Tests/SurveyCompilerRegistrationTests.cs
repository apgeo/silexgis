// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which survey compiler a program works with: the application and the build worker read the same
/// settings and must make the same choice of them.
/// </summary>
public sealed class SurveyCompilerRegistrationTests
{
    private const string Service = "http://therion.invalid:3100";

    [Theory]
    [InlineData("local", "", typeof(LocalSurveyCompiler))]
    [InlineData(" Local ", Service, typeof(LocalSurveyCompiler))]
    [InlineData("service", Service, typeof(ServiceSurveyCompiler))]
    [InlineData("SERVICE", Service, typeof(ServiceSurveyCompiler))]
    // No address: there is no service to go to.
    [InlineData("service", " ", typeof(NoSurveyCompiler))]
    [InlineData("none", Service, typeof(NoSurveyCompiler))]
    [InlineData("", Service, typeof(NoSurveyCompiler))]
    [InlineData("servcie", Service, typeof(NoSurveyCompiler))]
    [InlineData(null, null, typeof(NoSurveyCompiler))]
    public async Task The_application_and_a_build_worker_choose_the_same_compiler_by_the_same_settings(string? mode, string? url, Type compiler)
    {
        var configuration = Settings(mode, url);

        Chosen(new ServiceCollection().AddSilexGisGeodata(configuration)).ShouldBe(compiler);
        Chosen(await WorkersOwnAsync(configuration)).ShouldBe(compiler);
    }

    /// <summary>
    /// What goes to a worker's compile service is a survey and the secret the two share, and the
    /// machine's proxy, which is for the way to the server, is not to see them.
    /// </summary>
    [Fact]
    public async Task A_build_worker_reaches_its_compile_service_past_the_machines_proxy()
    {
        await using var provider = (await WorkersOwnAsync(Settings("service", Service))).BuildServiceProvider();

        HttpMessageHandler? handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ServiceSurveyCompiler.HttpClientName);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler;
        }

        handler.ShouldBeOfType<SocketsHttpHandler>().UseProxy.ShouldBeFalse();
    }

    private static Type? Chosen(IServiceCollection services)
    {
        services.Count(s => s.ServiceType == typeof(CompileTurns)).ShouldBe(1);
        return services.Where(s => s.ServiceType == typeof(ISurveyCompiler)).ShouldHaveSingleItem().ImplementationType;
    }

    /// <summary>What the worker's program is made of with these settings.</summary>
    private static async Task<IServiceCollection> WorkersOwnAsync(IConfiguration configuration)
    {
        var made = new ServiceCollection();
        var context = new WorkerCommandContext(configuration, TextWriter.Null, TextWriter.Null)
        {
            Handler = new WorkerServerStandIn(),
            Logging = logging => logging.ClearProviders(),
            Services = services =>
            {
                foreach (var service in services)
                {
                    ((ICollection<ServiceDescriptor>)made).Add(service);
                }
            },
        };
        // It has no address of a server to work for: it is made, says so and leaves.
        (await WorkerCommand.RunAsync(["--once"], context, CancellationToken.None)).ShouldBe(WorkerExitCodes.Usage);
        made.ShouldNotBeEmpty();
        return made;
    }

    private static IConfiguration Settings(string? mode, string? url) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["SurveyCompiler:Mode"] = mode, ["SurveyCompiler:Url"] = url })
        .Build();
}
