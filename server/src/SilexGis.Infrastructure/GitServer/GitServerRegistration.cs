// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The installation's own git server: its settings, the client that reaches it, and the lane its
/// jobs run on — here; the accounts and tokens, and the repositories and who may reach them, each
/// registered by a method of its own in a file of its own.
/// </summary>
public static partial class GitServerRegistration
{
    public static IServiceCollection AddGitServer(this IServiceCollection services)
    {
        services.AddOptions<GitServerOptions>()
            .BindConfiguration(GitServerOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GitServerOptions>, GitServerOptionsValidator>();

        // Redirects are not followed: an old name answers with one, and following it would trust a
        // name. No proxy: the git server is on the application's own network. No request logged by
        // the client: every address names people's git accounts and the repositories, and the class
        // logs its failures by kind.
        services.AddHttpClient(ForgejoGitServer.HttpClientName, (sp, client) =>
            {
                client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<GitServerOptions>>().Value.InternalUrl.TrimEnd('/') + "/");
                client.Timeout = ForgejoGitServer.CallTimeout + TimeSpan.FromSeconds(5);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
            })
            .RemoveAllLoggers();
        services.AddSingleton<GitServiceSession>();
        services.AddSingleton<ForgejoGitServer>();
        services.AddSingleton<IGitServer>(sp => sp.GetRequiredService<ForgejoGitServer>());
        services.AddScoped<GitServerSyncQueue>();
        services.AddScoped<GitServerBootstrap>();
        services.AddHostedService<GitServerWorker>();
        services.AddHostedService<GitServerScheduler>();
        return services;
    }
}
