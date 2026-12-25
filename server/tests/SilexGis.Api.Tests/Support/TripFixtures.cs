// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Trips and the ground they name, for the tests that ask one question of the trip listing, its
/// counts and its map. Trips go in through the application; features go straight into the tables,
/// because what such a test needs of one is its place in the hierarchy and who may see it.
/// </summary>
public sealed class TripFixtures(SilexGisApiFactory factory, HttpClient owner, Guid ownerUserId)
{
    public async Task<Guid> TripAsync(
        string title,
        string tripDate = "2026-04-10",
        string? tripDateEnd = null,
        string visibility = "authenticated",
        (double Lon, double Lat)? at = null,
        (double Lon, double Lat)? meetingAt = null,
        bool hadIncident = false,
        long? tripTypeId = null,
        Guid? organizingCavingGroupId = null,
        object[]? participants = null)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title,
            tripDate,
            tripDateEnd,
            tripTypeId,
            hadIncident,
            visibility,
            organizingCavingGroupId,
            caveIds = Array.Empty<Guid>(),
            participants = participants ?? [],
            geom = PointOf(at),
            meetingGeom = PointOf(meetingAt),
        });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// A feature inside another, with the derived halves of the hierarchy written as the
    /// application writes them: the containment edge, the ancestor array and its closure, and the
    /// protection a feature inherits from anything above it.
    /// </summary>
    public async Task<Guid> FeatureAsync(
        string name,
        FeatureKind kind = FeatureKind.Generic,
        Guid? parentId = null,
        Visibility visibility = Visibility.Public,
        bool locationProtected = false,
        Guid? cavingGroupId = null,
        (double Lon, double Lat)? entranceAt = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var id = await AddAsync(db, name, kind, parentId, visibility, locationProtected, cavingGroupId, null);
        if (entranceAt is { } at)
        {
            var entrance = await AddAsync(
                db, $"{name} entrance", FeatureKind.CaveEntrance, id, visibility, false, cavingGroupId,
                new Point(at.Lon, at.Lat) { SRID = 4326 });
            db.Set<CaveEntrance>().Add(new CaveEntrance
            {
                Id = entrance,
                CaveFeatureId = id,
                IsMain = true,
                EntranceTypeId = await db.EntranceTypes.Select(t => t.Id).FirstAsync(),
            });
            await db.SaveChangesAsync();
        }

        return id;
    }

    /// <summary>Records that a trip went to a feature, under one of the trip roles.</summary>
    public async Task NameAsync(Guid tripId, Guid featureId, string roleCode = "trip-work-area")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await TripRoleLinks.NameFeatureAsync(db, tripId, featureId, roleCode, null, default)).ShouldBeTrue();
        await db.SaveChangesAsync();
    }

    public async Task EntryAsync(Guid userId, AccessEffect effect, AccessAction actions, AccessScopeKind scope, Guid scopeId)
    {
        await using var services = factory.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = AccessDomain.Features,
            Actions = actions,
            ScopeKind = scope,
            // A place is anchored through the hierarchy's own column, anything else by its id.
            ScopeFeatureId = scope is AccessScopeKind.Subtree or AccessScopeKind.Object ? scopeId : null,
            ScopeId = scope is AccessScopeKind.Subtree or AccessScopeKind.Object ? null : scopeId,
        });
        await db.SaveChangesAsync();
    }

    public static async Task<JsonElement> JsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>The stable code a refused read carries.</summary>
    public static async Task<string?> RefusalAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{url}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString();
    }

    private static object? PointOf((double Lon, double Lat)? at) =>
        at is { } point ? new { type = "Point", coordinates = new[] { point.Lon, point.Lat } } : null;

    private async Task<Guid> AddAsync(
        SilexGisDbContext db,
        string name,
        FeatureKind kind,
        Guid? parentId,
        Visibility visibility,
        bool locationProtected,
        Guid? cavingGroupId,
        Geometry? geom)
    {
        var id = Guid.CreateVersion7();
        var parent = parentId is null
            ? null
            : await db.Features.AsNoTracking().SingleAsync(f => f.Id == parentId);
        Guid[] ancestors = [id, .. parent?.AncestorIds ?? []];
        db.Features.Add(new Feature
        {
            Id = id,
            Name = name,
            Kind = kind,
            // An entrance is of no type; a cave and an area each are.
            FeatureTypeId = await db.FeatureTypes.Where(t => t.BoundKind == kind)
                .Select(t => (long?)t.Id).FirstOrDefaultAsync(),
            OwnerUserId = ownerUserId,
            CavingGroupId = cavingGroupId,
            Visibility = visibility,
            LocationProtected = locationProtected,
            IsProtectedEffective = locationProtected || parent?.IsProtectedEffective == true,
            AncestorIds = ancestors,
            Geom = geom,
        });
        foreach (var ancestorId in ancestors)
        {
            db.FeatureAncestors.Add(new FeatureAncestor { FeatureId = id, AncestorId = ancestorId });
        }

        if (parentId is { } containedBy)
        {
            db.FeatureHierarchyEdges.Add(
                new FeatureHierarchyEdge { ParentId = containedBy, ChildId = id, IsPrimary = true });
        }

        await db.SaveChangesAsync();
        if (kind == FeatureKind.Cave)
        {
            db.Set<Cave>().Add(new Cave
            {
                Id = id,
                CaveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync(),
            });
            await db.SaveChangesAsync();
        }

        return id;
    }
}
