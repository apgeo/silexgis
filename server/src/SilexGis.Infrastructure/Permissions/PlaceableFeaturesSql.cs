// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// The features a caller may read <em>and</em> place exactly, as a query to compose into a larger
/// statement.
/// </summary>
/// <remarks>
/// <para>
/// For the questions where naming a feature is as good as placing it: a trip carries its own exact
/// geometry, so saying that it reached a guarded place positions that place by proximity. Such a
/// question needs both gates on every feature it passes through, and asking them of the database
/// in the same statement is what lets it count and narrow without first carrying the features out.
/// </para>
/// <para>
/// Neither gate is written here. Readability is the walk every listing composes, and placement is
/// the fragment the map layers splice, whose agreement with <see cref="FeatureProtection"/> is
/// pinned by tests of its own.
/// </para>
/// </remarks>
public static class PlaceableFeaturesSql
{
    /// <param name="use">
    /// A short word naming this use of the fragment within the statement it is composed into. The
    /// parameters carry it in their names, so two uses in one statement must differ.
    /// </param>
    public static IQueryable<Feature> For(SilexGisDbContext db, AccessContext ctx, string use)
    {
        var (exactSql, parameters) = AccessSql.ExactViewFragment(ctx, "f");
        var (sql, prefixed) = ComposedStatement.Prefixed(
            $"SELECT f.* FROM features f WHERE f.deleted_at IS NULL AND {exactSql}", parameters, use + "_");
        return db.Features.FromSqlRaw(sql, prefixed)
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers);
    }
}
