// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The world of <see cref="PipelineRightsWorld"/> — its accounts, club, caves and rules, made through
/// the routes — on an installation whose git server is switched on: a <see cref="FakeGitServer"/>
/// unless the test gives the settings of a running one. Nothing runs by itself: a test runs each
/// reconciliation when it means to.
/// </summary>
/// <remarks>Every account, cave and repository is invented.</remarks>
internal sealed class HostedWorld : IAsyncDisposable
{
    public const string PublicUrl = "https://git.club.invalid";

    private readonly string suffix = Guid.NewGuid().ToString("N")[..6];
    private readonly Dictionary<string, long> remoteIds = [];

    private HostedWorld(PipelineRightsWorld rights, FakeGitServer? fake)
    {
        Rights = rights;
        Fake = fake;
    }

    public PipelineRightsWorld Rights { get; }

    /// <summary>The stand-in git server; null when the world runs against a real one.</summary>
    public FakeGitServer? Fake { get; }

    public FakeGitServer Server => Fake ?? throw new InvalidOperationException("This world runs against a real git server.");

    public SilexGisApiFactory Factory => Rights.Factory;

    public PipelineRightsWorld.Account this[string name] => Rights[name];

    /// <summary>
    /// A world on the stand-in server, or on a real one when <paramref name="real"/> gives its
    /// settings — taken as SilexGIS's own already, since a real server is shared between tests.
    /// </summary>
    public static async Task<HostedWorld> CreateAsync(
        string connectionString, GitServerOptions? real = null, Action<IServiceCollection>? more = null, FakeSurveyCompiler? compiler = null)
    {
        var fake = real is null ? new FakeGitServer() : null;
        var rights = await PipelineRightsWorld.CreateAsync(connectionString, compiler: compiler, configure: services =>
        {
            if (fake is not null)
            {
                services.RemoveAll<IGitServer>();
                services.AddSingleton<IGitServer>(fake);
            }

            foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(GitServerScheduler)).ToList())
            {
                services.Remove(scheduler);
            }

            services.PostConfigure<GitServerOptions>(o =>
            {
                o.Enabled = true;
                o.PublicUrl = real?.PublicUrl ?? PublicUrl;
                o.ServicePassword = real?.ServicePassword ?? "invented-service-password";
                if (real is not null)
                {
                    o.InternalUrl = real.InternalUrl;
                    o.Organization = real.Organization;
                    o.ServiceUser = real.ServiceUser;
                }
            });
            more?.Invoke(services);
        });

        var world = new HostedWorld(rights, fake);

        // The class's database outlives each test's world, and each world's git server starts empty:
        // what an earlier test left would be read as somebody else's at the first look.
        await world.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE pipeline_projects SET hosted_repository = NULL WHERE hosted_repository IS NOT NULL; "
            + "DELETE FROM git_tokens; DELETE FROM git_hosted_repository_caves; DELETE FROM git_hosted_repositories; "
            + "DELETE FROM git_accounts; DELETE FROM git_server_state; DELETE FROM processing_jobs WHERE kind LIKE 'git-%'"));
        if (real is not null)
        {
            await world.DbAsync(async db =>
            {
                var state = await GitServerSql.StateAsync(db, CancellationToken.None);
                state.AdoptedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
            });
        }

        return world;
    }

    /// <summary>A name unique to this world, for a repository or an account.</summary>
    public string Unique(string stem) => $"{stem}-{suffix}";

    /// <summary>A git account for the world's account <paramref name="name"/>, made through the route; its number on the server.</summary>
    public async Task<long> GitAccountAsync(string name)
    {
        var made = await this[name].Client.PostAsJsonAsync("/api/v1/me/git-account", new { username = Unique("g" + name.ToLowerInvariant()) });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var id = await DbAsync(db => db.GitAccounts.Where(a => a.UserId == this[name].Id).Select(a => a.RemoteId!.Value).SingleAsync());
        remoteIds[name] = id;
        return id;
    }

    public long RemoteId(string name) => remoteIds[name];

    /// <summary>The body of a link to a repository on the git server.</summary>
    public static object HostedBody(
        string repository, bool existing = false, string name = "Hosted survey", string branch = "main", JsonObject? definition = null, bool watching = false) => new
    {
        name,
        repositoryUrl = (string?)null,
        branch,
        definition = definition ?? DefaultSettings.Document(),
        watching,
        hosted = new { name = repository, existing },
    };

    /// <summary>Where the stand-in server's repository is cloned from: the address a hosted link carries.</summary>
    public static string CloneUrl(string repository) => $"{PublicUrl}/{FakeGitServer.Organization}/{repository}.git";

    /// <summary>The body that changes a hosted link: its address as it carries it, and no hosted source.</summary>
    public static object UpdateBody(string repository, string branch = "main", string name = "Hosted survey") =>
        PipelineRightsWorld.LinkBody(CloneUrl(repository), name: name, branch: branch);

    public Task<HttpResponseMessage> PostHostedAsync(Guid caveId, string repository, string by = "owner", bool existing = false,
        string branch = "main", JsonObject? definition = null, bool watching = false) =>
        this[by].Client.PostAsJsonAsync(
            $"/api/v1/caves/{caveId}/pipeline-projects", HostedBody(repository, existing, branch: branch, definition: definition, watching: watching));

    /// <summary>A link to the hosted repository <paramref name="repository"/>, made or attached through the route; its id.</summary>
    public async Task<Guid> HostedLinkAsync(Guid caveId, string repository, string by = "owner", bool existing = false,
        string branch = "main", JsonObject? definition = null, bool watching = false)
    {
        var response = await PostHostedAsync(caveId, repository, by, existing, branch, definition, watching);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>One reconciliation, run as the git server's lane would run it.</summary>
    public async Task SyncAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.GitServerSync);
        await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.GitServerSync }, CancellationToken.None);
    }

    /// <summary>The level the stand-in server holds for <paramref name="account"/> on <paramref name="repository"/>.</summary>
    public async Task<GitCollaboration> LevelAsync(string repository, string account) =>
        (await Server.ListCollaboratorsAsync(repository, CancellationToken.None)).GetValueOrDefault(RemoteId(account));

    /// <summary>Who besides the service account may push <paramref name="branch"/>; null when the branch has no rule.</summary>
    public async Task<IReadOnlyList<long>?> PushersAsync(string repository, string branch = "main") =>
        (await Server.BranchRuleAsync(repository, branch, CancellationToken.None))?.Pushers;

    /// <summary>How many reconciliations are queued and not yet taken.</summary>
    public Task<int> QueuedRunsAsync() => DbAsync(db => db.ProcessingJobs
        .CountAsync(j => j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued));

    public Task<T> DbAsync<T>(Func<SilexGisDbContext, Task<T>> read) => Rights.DbAsync(read);

    public Task DbAsync(Func<SilexGisDbContext, Task> write) => Rights.DbAsync(write);

    public ValueTask DisposeAsync() => Rights.DisposeAsync();
}
