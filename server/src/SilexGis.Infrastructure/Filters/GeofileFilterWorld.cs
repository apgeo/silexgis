// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Filters;

/// <summary>
/// Uploaded geodata files — GPX tracks, KML, GeoJSON, shapefiles — as a filterable world.
/// </summary>
/// <remarks>
/// A layer tied to a cave is drawn of that cave, and the geofile list leaves it out entirely for a
/// reader who may not place that cave exactly — not listed, not counted. This world leaves it out the
/// same way, from the same rule, before the filter, the count and the page, so the filter is never a
/// second way to ask the list's question with a more generous answer. Every layer it does return shows
/// its reader its footprint whole, which is therefore what a position condition is decided on.
/// </remarks>
public sealed class GeofileFilterWorld(SilexGisDbContext db, FeatureProtection protection, FeatureFilterWorld anchors)
    : ProtectedFilterWorld<Geofile>
{
    public const string Key = GeofileFilterFields.World;

    public override string World => Key;

    protected override AccessDomain Domain => AccessDomain.Geofiles;

    // Read only by the base class's own visibility, which this world replaces below.
    protected override IQueryable<Geofile> Rows => db.Geofiles.AsNoTracking();

    protected override Expression<Func<Geofile, string?>> NameOf => g => g.Name;

    protected override Expression<Func<Geofile, string?>> OwnerName =>
        g => db.Users.Where(u => u.Id == g.OwnerUserId).Select(u => u.DisplayName).FirstOrDefault();

    protected override string Symbol => Key;

    protected override string? SubtitleOf(Geofile row) => row.Description;

    protected override IReadOnlyList<FieldDescriptor> OwnFields => GeofileFilterFields.Own;

    protected override async ValueTask<IReadOnlyDictionary<ConditionNode, Guid[]>> PositionsAsync(
        AccessContext caller, FilterNode? where, CancellationToken ct) =>
        await PositionConditions.ResolveAsync(
            anchors,
            caller,
            where,
            async ask => await PositionMembershipSql.FootprintsAsync(db, FootprintTable.Geofiles, ask, ct),
            ct);

    protected override Expression<Func<Geofile, bool>>? OwnLeaf(ConditionNode condition) =>
        condition.Field switch
        {
            GeofileFilterFields.Format => FilterLeaves.EnumField<Geofile, GeofileFormat>(condition, g => g.Format),
            _ => null,
        };

    // The geofile list's own rule, from its one home.
    protected override async ValueTask<IQueryable<Geofile>> VisibleAsync(AccessContext caller, CancellationToken ct) =>
        await GeofileReads.ShownAsync(db, protection, caller, ct);
}
