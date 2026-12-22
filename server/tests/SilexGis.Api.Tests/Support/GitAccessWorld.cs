// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An installation with a git server switched on, its git server a <see cref="FakeGitServer"/>,
/// and nothing running by itself: no worker drains the queue and no timer queues a reconciliation,
/// so a test runs each reconciliation, each sweep, when it means to.
/// </summary>
internal sealed class GitAccessWorld : IDisposable
{
    public const string PublicUrl = "https://git.club.invalid";

    public GitAccessWorld(string connectionString, IDictionary<string, string?>? settings = null, Action<IServiceCollection>? more = null)
    {
        Server = new FakeGitServer();
        var all = new Dictionary<string, string?>
        {
            ["Pipeline:GitServer:Enabled"] = "true",
            ["Pipeline:GitServer:PublicUrl"] = PublicUrl,
            ["Pipeline:GitServer:ServicePassword"] = "invented-service-password",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        var server = Server;
        Factory = new SilexGisApiFactory(connectionString, all, services =>
        {
            services.RemoveAll<IGitServer>();
            services.AddSingleton<IGitServer>(server);
            JobWorkers.RemoveFrom(services);
            foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(GitServerScheduler)).ToList())
            {
                services.Remove(scheduler);
            }

            more?.Invoke(services);
        });

        // The class's database outlives each test's world, and each world's git server starts
        // empty: what an earlier test left would be read as somebody else's at the first look.
        DbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DELETE FROM git_tokens; DELETE FROM git_hosted_repository_caves; DELETE FROM git_hosted_repositories; "
            + "DELETE FROM git_accounts; DELETE FROM git_server_state; DELETE FROM processing_jobs WHERE kind LIKE 'git-%'"))
            .GetAwaiter().GetResult();
    }

    public FakeGitServer Server { get; }

    public SilexGisApiFactory Factory { get; }

    /// <summary>One reconciliation, run as the git server's lane would run it.</summary>
    public Task SyncAsync() => RunAsync(ProcessingJobKinds.GitServerSync);

    /// <summary>One sweep of the tokens.</summary>
    public Task SweepAsync() => RunAsync(ProcessingJobKinds.GitTokenSweep);

    /// <summary>A person signed in, with a client.</summary>
    public async Task<(Guid Id, HttpClient Client)> PersonAsync(string email, string role = SilexGis.Domain.GlobalRoles.Viewer)
    {
        var id = await AuthHelper.CreateUserAsync(Factory, role, email);
        return (id, await AuthHelper.BearerClientAsync(Factory, email));
    }

    /// <summary>A person with a git account under <paramref name="username"/>.</summary>
    public async Task<(Guid Id, HttpClient Client, long RemoteId)> PersonWithAccountAsync(string email, string username)
    {
        var (id, client) = await PersonAsync(email);
        var made = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username });
        if (!made.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"No git account: {(int)made.StatusCode} {await made.Content.ReadAsStringAsync()}");
        }

        return (id, client, (await DbAsync(db => db.GitAccounts.SingleAsync(a => a.UserId == id))).RemoteId!.Value);
    }

    /// <summary>A token made through the route: its row id and its secret.</summary>
    public static async Task<(Guid Id, string Secret)> TokenAsync(HttpClient client, string name, string access = "read")
    {
        var made = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name, access });
        if (!made.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"No token: {(int)made.StatusCode} {await made.Content.ReadAsStringAsync()}");
        }

        var body = await made.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("token").GetProperty("id").GetGuid(), body.GetProperty("secret").GetString()!);
    }

    public async Task<T> DbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    public async Task DbAsync(Func<SilexGisDbContext, Task> write)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await write(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    /// <summary>Moves a pending row's birth back past the minute in which it may still be finished.</summary>
    /// <remarks>The table and the key are the test's own constants, never input.</remarks>
    public Task AgeAsync(string table, string key, object id) =>
#pragma warning disable EF1002
        DbAsync(db => db.Database.ExecuteSqlRawAsync(
            $"UPDATE {table} SET created_at = created_at - interval '2 minutes' WHERE {key} = @id", new NpgsqlParameter("id", id)));
#pragma warning restore EF1002

    /// <summary>
    /// How many values in the whole database hold <paramref name="needle"/>: every text, varchar and
    /// json column of every table, read whole.
    /// </summary>
    public Task<int> RowsHoldingAsync(string needle) => DbAsync(async db =>
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        var columns = new List<(string Table, string Column)>();
        await using (var list = new NpgsqlCommand(
            "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'public' "
            + "AND data_type IN ('text', 'character varying', 'character', 'json', 'jsonb')", connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var found = 0;
        foreach (var (table, column) in columns)
        {
            await using var count = new NpgsqlCommand(
                $"SELECT count(*) FROM \"{table}\" WHERE \"{column}\"::text LIKE '%' || @needle || '%'", connection);
            count.Parameters.AddWithValue("needle", needle);
            found += Convert.ToInt32(await count.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        return found;
    });

    public void Dispose() => Factory.Dispose();

    private async Task RunAsync(string kind)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == kind);
        await handler.ExecuteAsync(new ProcessingJob { Kind = kind }, CancellationToken.None);
    }
}
