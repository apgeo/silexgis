// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Puts a second writer inside a request's read-modify-write window, deterministically.
/// </summary>
/// <remarks>
/// A collision needs two writers who have both read a row before either saves, and a handler that
/// reads and saves inside one request leaves no seam to stand in. This makes one: another
/// connection changes the row and holds its transaction open, the request under test then reads the
/// row as it was (a read waits for nobody) and blocks on its own update, and once the database
/// reports a statement waiting on a lock the other writer commits. The request's update is then
/// evaluated against a row that is no longer the one it read, which is exactly the lost-update
/// case and not an approximation of it.
/// </remarks>
public static class AnotherWriterFirst
{
    public static async Task<HttpResponseMessage> SendAsync(
        SilexGisApiFactory factory, string otherWritersStatement, Func<Task<HttpResponseMessage>> request)
    {
        // The other writer is an ordinary context of the application's own, so it authenticates
        // exactly as the application does; the connection string a context hands back has its
        // password removed.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await db.Database.ExecuteSqlRawAsync(otherWritersStatement))
            .ShouldBe(1, "the other writer must change exactly the row under test");

        var pending = request();

        // Only a wait for this writer's own row counts. Any session of the database waiting for any
        // lock used to do, and the application's background work takes locks as well: on a busy
        // machine one of those was seen first, this writer committed before the request had read
        // anything, and the request then met a finished write and rightly went through.
        await LockWaits.UntilParkedAsync(db, 1, pending, behindThisSession: true);

        await transaction.CommitAsync();
        return await pending;
    }
}
