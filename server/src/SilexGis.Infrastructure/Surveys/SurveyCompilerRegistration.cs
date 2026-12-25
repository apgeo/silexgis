// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>Which survey compiler a program that compiles works with: the application, and a build worker.</summary>
public static class SurveyCompilerRegistration
{
    /// <summary>
    /// Whether surveys are compiled, and where, is the choice of whoever set the program up, made once
    /// at start-up: none unless it was asked for, and none for a mode nobody knows. One home for the
    /// application and the build worker, so the same setting never means two things.
    /// </summary>
    /// <param name="services">The program's services; its <see cref="SurveyCompilerOptions"/> are bound by the program itself.</param>
    /// <param name="configuration">The program's settings.</param>
    /// <param name="toService">In service mode, what the program has to say about how the service is reached.</param>
    public static IServiceCollection AddSurveyCompiler(
        this IServiceCollection services, IConfiguration configuration, Action<IHttpClientBuilder>? toService = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var choice = configuration.GetSection(SurveyCompilerOptions.SectionName).Get<SurveyCompilerOptions>();
        if (choice?.IsLocal == true)
        {
            services.AddSingleton<ISurveyCompiler, LocalSurveyCompiler>();
        }
        else if (choice?.IsService == true)
        {
            var client = services.AddHttpClient(ServiceSurveyCompiler.HttpClientName);
            toService?.Invoke(client);
            services.AddSingleton<ISurveyCompiler, ServiceSurveyCompiler>();
        }
        else
        {
            services.AddSingleton<ISurveyCompiler, NoSurveyCompiler>();
        }

        // The turns every caller of the compiler takes before it hands a project over.
        services.AddSingleton<CompileTurns>();
        return services;
    }
}
