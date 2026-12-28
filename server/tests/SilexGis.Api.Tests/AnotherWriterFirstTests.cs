// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The helper the lost-update tests stand on: the other writer lets go only once the request under
/// test is waiting for it, whatever else in the database is waiting for something at that moment.
/// </summary>
public sealed class AnotherWriterFirstTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory = new(postgres.ConnectionString);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task Somebody_elses_wait_for_somebody_elses_lock_does_not_let_the_other_writer_go()
    {
        await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE race_probe (id int PRIMARY KEY, value int NOT NULL)");
            return await db.Database.ExecuteSqlRawAsync("INSERT INTO race_probe VALUES (1, 0)");
        });

        // Two sessions that have nothing to do with the race: one holds a lock, one waits for it.
        await using var holderScope = factory.Services.CreateAsyncScope();
        var holder = holderScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var held = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(4711)");
        var bystander = WithDbAsync(db => db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(4711)"));
        await LockWaits.UntilParkedAsync(holder, 1, bystander, "the bystander", behindThisSession: true);

        // A request slow to start, as on a busy machine: it reads the row, then changes it.
        var raced = await AnotherWriterFirst.SendAsync(
            factory,
            "UPDATE race_probe SET value = 1 WHERE id = 1",
            async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                var read = await WithDbAsync(async db =>
                {
                    var value = await db.Database.SqlQueryRaw<int>(
                        "SELECT value AS \"Value\" FROM race_probe WHERE id = 1").SingleAsync();
                    await db.Database.ExecuteSqlRawAsync("UPDATE race_probe SET value = value + 10 WHERE id = 1");
                    return value;
                });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{read}") };
            });

        (await raced.Content.ReadAsStringAsync()).ShouldBe(
            "0", "the request must have read the row before the other writer committed its change");
        (await WithDbAsync(db => db.Database.SqlQueryRaw<int>(
            "SELECT value AS \"Value\" FROM race_probe WHERE id = 1").SingleAsync())).ShouldBe(11);

        bystander.IsCompleted.ShouldBeFalse("the bystander must have been waiting all along, or it was no control");
        await held.CommitAsync();
        await bystander;
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }
}
