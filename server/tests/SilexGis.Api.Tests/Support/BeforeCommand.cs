// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Has something else happen between two reads of one piece of work: before the query of that number, once.
/// With the number raised from one until nothing happens any more, every moment between its reads is tried.
/// </summary>
public sealed class BeforeCommand(int number, Func<Task> happens) : DbCommandInterceptor
{
    private int seen;

    public bool Happened => seen >= number;

    /// <summary>A context of its own over the same database, whose queries this one counts.</summary>
    public SilexGisDbContext Over(DbContextOptions<SilexGisDbContext> options) =>
        new(new DbContextOptionsBuilder<SilexGisDbContext>(options).AddInterceptors(this).Options);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (++seen == number)
        {
            await happens();
        }

        return result;
    }
}
