// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Common;

/// <summary>
/// One moment of the database for an answer that is read in several statements.
/// </summary>
/// <remarks>
/// Two statements outside a transaction see two different states of the database, so a count and
/// the page it belongs to, or a total and the parts it is made of, can disagree by whatever was
/// written in between: "15 of 14". Everything read until the snapshot is disposed is read as of its
/// first statement. For reads only, at repeatable read: it takes no lock and blocks nobody.
/// </remarks>
public static class ReadSnapshot
{
    public static Task<IDbContextTransaction> BeginAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
}
