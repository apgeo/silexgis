// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

public sealed class PersistenceTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    public PersistenceTests(PostgresFixture postgres) => factory = new SilexGisApiFactory(postgres.ConnectionString);

    [Fact]
    public async Task Postgis_extension_is_installed_and_answers_spatial_sql()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var version = await db.Database
            .SqlQuery<string>($"SELECT postgis_full_version() AS \"Value\"")
            .SingleAsync();
        version.ShouldContain("POSTGIS=");

        var srid = await db.Database
            .SqlQuery<int>($"SELECT ST_SRID(ST_SetSRID(ST_MakePoint(25.58, 45.65), 4326)) AS \"Value\"")
            .SingleAsync();
        srid.ShouldBe(4326);
    }

    [Fact]
    public async Task Taxonomies_are_seeded_idempotently()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        (await db.CaveTypes.AnyAsync(x => x.Code == "cave")).ShouldBeTrue();
        (await db.EntranceTypes.AnyAsync(x => x.Code == "natural")).ShouldBeTrue();
        (await db.RockTypes.AnyAsync(x => x.Code == "limestone")).ShouldBeTrue();
        (await db.FeatureTypes.CountAsync()).ShouldBeGreaterThanOrEqualTo(30);

        // Feature types drive the data-driven kinds: category, accepted geometry, whether a
        // kind may exist outside a containing feature, and what a caller without exact view
        // is shown of a protected one.
        var area = await db.FeatureTypes.SingleAsync(x => x.Code == "karst_area");
        area.Category.ShouldBe(FeatureCategory.Area);
        area.AcceptedGeometryClasses.ShouldContain(GeometryClass.Polygon);
        area.RequiresParent.ShouldBeFalse();
        area.ProtectedDisplay.ShouldBe(ProtectedDisplay.SnapPoint);
        (await db.FeatureTypes.SingleAsync(x => x.Code == "cave_sector")).RequiresParent.ShouldBeTrue();

        // The shapes a cave-navigation device's data lands in. A place and an area inside a
        // cave are meaningless outside one and are withheld rather than snapped: a scatter of
        // snapped points inside one cave outlines the cave the protection was flipped to hide.
        var cavePlace = await db.FeatureTypes.SingleAsync(x => x.Code == "cave_place");
        cavePlace.Category.ShouldBe(FeatureCategory.Underground);
        cavePlace.RequiresParent.ShouldBeTrue();
        cavePlace.ProtectedDisplay.ShouldBe(ProtectedDisplay.Withhold);

        var caveArea = await db.FeatureTypes.SingleAsync(x => x.Code == "cave_area");
        caveArea.Category.ShouldBe(FeatureCategory.Underground);
        caveArea.RequiresParent.ShouldBeTrue();
        caveArea.ProtectedDisplay.ShouldBe(ProtectedDisplay.Withhold);

        // A surface area is a named grouping above ground with no geometry of its own.
        var surfaceArea = await db.FeatureTypes.SingleAsync(x => x.Code == "surface_area");
        surfaceArea.Category.ShouldBe(FeatureCategory.Area);
        surfaceArea.RequiresParent.ShouldBeFalse();
        surfaceArea.ProtectedDisplay.ShouldBe(ProtectedDisplay.SnapPoint);
        surfaceArea.PropertiesSchema.ShouldNotBeNull();
        surfaceArea.PropertiesSchema.ShouldContain("speleolocGeneralAreaIdentifier");

        // A geological unit is an area kind whose lithology enum is exactly the vocabulary in
        // code, and whose properties hold nothing locating.
        var unit = await db.FeatureTypes.SingleAsync(x => x.Code == FeatureTypeSeeds.GeologicalUnit);
        unit.Category.ShouldBe(FeatureCategory.Area);
        unit.RequiresParent.ShouldBeFalse();
        unit.ProtectedDisplay.ShouldBe(ProtectedDisplay.SnapPoint);
        unit.AcceptedGeometryClasses.ShouldBe([GeometryClass.Polygon, GeometryClass.MultiPolygon], ignoreOrder: true);
        unit.PropertiesSchema.ShouldNotBeNull();
        using (var unitSchema = JsonDocument.Parse(unit.PropertiesSchema))
        {
            var declared = unitSchema.RootElement.GetProperty("properties");
            declared.EnumerateObject().Select(p => p.Name)
                .ShouldBe(["lithology", "formation", "age", "source"], ignoreOrder: true);
            declared.GetProperty("lithology").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
                .ShouldBe(SilexGis.Domain.Geo.Lithology.Classes.Select(c => c.Code));
        }

        // A structural reading is a point kind that needs no parent, snapped like the other point
        // kinds, whose properties hold its plane and nothing locating.
        var reading = await db.FeatureTypes.SingleAsync(x => x.Code == FeatureTypeSeeds.StructuralMeasurement);
        reading.Category.ShouldBe(FeatureCategory.Surface);
        reading.RequiresParent.ShouldBeFalse();
        reading.ProtectedDisplay.ShouldBe(ProtectedDisplay.SnapPoint);
        reading.AcceptedGeometryClasses.ShouldBe([GeometryClass.Point, GeometryClass.MultiPoint], ignoreOrder: true);
        reading.PropertiesSchema.ShouldNotBeNull();
        using (var readingSchema = JsonDocument.Parse(reading.PropertiesSchema))
        {
            readingSchema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name)
                .ShouldBe(["measurement_type", "dip_direction", "dip", "note", "measured_on"], ignoreOrder: true);
        }

        // Lineaments and geophysical surveys: lines, and anomalies as marks or outlines. None needs a
        // parent, and what a reader without exact view is shown of them is the ordinary answer.
        GeometryClass[] lines = [GeometryClass.LineString, GeometryClass.MultiLineString];
        GeometryClass[] marksAndOutlines =
            [GeometryClass.Point, GeometryClass.MultiPoint, GeometryClass.Polygon, GeometryClass.MultiPolygon];
        foreach (var (code, shapes) in new[]
        {
            (FeatureTypeSeeds.Lineament, lines),
            (FeatureTypeSeeds.GeophysicalLine, lines),
            (FeatureTypeSeeds.GeophysicalAnomaly, marksAndOutlines),
        })
        {
            var kind = await db.FeatureTypes.SingleAsync(x => x.Code == code);
            kind.Category.ShouldBe(FeatureCategory.Surface, code);
            kind.RequiresParent.ShouldBeFalse(code);
            kind.ProtectedDisplay.ShouldBe(ProtectedDisplay.SnapPoint, code);
            kind.AcceptedGeometryClasses.ShouldBe(shapes, ignoreOrder: true, code);
            kind.PropertiesSchema.ShouldNotBeNull(code);
        }

        // The place's identifier keys, asserted as a set and as a shape.
        //
        // Flat and primitive is the contract, not a preference: the typed-properties renderers
        // show only top-level string/number/integer/boolean values, so a key nested one level
        // down would be stored, validated and synced and never once displayed.
        //
        // And nothing locating may join them. The property document is emitted verbatim to
        // every reader that can see the row, including a share-token visitor whose geometry was
        // withheld, with no protection filter anywhere on that path — so the closed list below
        // is what makes "no coordinates in properties" a thing a test refuses rather than a
        // thing a reviewer remembers. A depth alone locates nothing; a bearing or a distance
        // from a named point would, which is why neither is here.
        string[] placeKeys =
        [
            "speleolocPci",
            "speleolocQcri",
            "speleolocCaveLocalIndex",
            "speleolocGeneralAreaIdentifier",
            "speleolocDepthInCave",
            "speleolocSchemaVersion",
        ];
        cavePlace.PropertiesSchema.ShouldNotBeNull();
        using (var schema = JsonDocument.Parse(cavePlace.PropertiesSchema))
        {
            schema.RootElement.GetProperty("type").GetString().ShouldBe("object");
            var declared = schema.RootElement.GetProperty("properties");
            declared.EnumerateObject().Select(p => p.Name).ShouldBe(placeKeys, ignoreOrder: true);
            foreach (var key in placeKeys)
            {
                declared.GetProperty(key).GetProperty("type").GetString()
                    .ShouldBeOneOf("string", "number", "integer", "boolean");
                declared.GetProperty(key).GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
            }
        }

        // Typed-properties schemas ship (and backfill) for selected feature types.
        var sinkhole = await db.FeatureTypes.SingleAsync(x => x.Code == "sinkhole");
        sinkhole.PropertiesSchema.ShouldNotBeNull();
        sinkhole.PropertiesSchema.ShouldContain("depth_m");

        // A doline is drawn as a rim as often as it is dropped as a marker, and its area,
        // circularity and long axis are only measurable from the rim — so the kind carries
        // both, and it is the outline half that this pins, the marker half being the one it
        // shipped with.
        sinkhole.AcceptedGeometryClasses.ShouldContain(GeometryClass.Point);
        sinkhole.AcceptedGeometryClasses.ShouldContain(GeometryClass.Polygon);
        sinkhole.AcceptedGeometryClasses.ShouldContain(GeometryClass.MultiPolygon);

        // Link kinds are security-bearing: a locating link to a protected feature is redacted.
        var associatedCave = await db.LinkKinds.SingleAsync(x => x.Code == "associated_cave");
        associatedCave.Locating.ShouldBeTrue();

        // Resource-link relation vocabulary: the seeded codes are the exchange contract,
        // and Directed is semantics-bearing (it decides whether a link must carry a main
        // member or must not), so each seeded row's flag is pinned here.
        (string Code, bool Directed)[] relations =
        [
            ("same-object", false),
            ("related-to", false),
            ("contains", true),
            ("documents", true),
            ("derived-from", true),
            ("adjacent-to", false),
            ("duplicate-of", true),
            ("needs-clarification", false),

            // The trip roles. Every one is directed with the trip as the main member, which is
            // what makes a role-filtered field read one way from the trip and the other way
            // from what the trip named; an undirected role would be ambiguous the moment two
            // trips shared a link. Directedness also cannot be changed once any installation
            // has linked with the code, so it is pinned per row here rather than in bulk.
            ("trip-work-area", true),
            ("trip-objective", true),
            ("trip-visited", true),
            ("trip-surveyed", true),
            ("trip-discovered", true),
            ("trip-dug", true),
            ("trip-photographed", true),
            ("trip-searched-not-found", true),
            ("trip-lead", true),
            ("trip-follows-on-from", true),

            // The later arrivals, appended in shipping order: the reading-of relation, then
            // the raster-map vocabulary. All directed — the map codes deliberately so, because
            // edit rights on a map declaration and on a station pin follow the main (document)
            // member, and only a directed relation has one.
            ("text-of", true),
            ("map-plan-of", true),
            ("map-profile-of", true),
            ("map-other-of", true),
            ("map-station-point", true),
        ];
        foreach (var (code, directed) in relations)
        {
            var row = await db.ResLinkRelationTypes.SingleAsync(x => x.Code == code);
            row.Directed.ShouldBe(directed, code);
            (row.InverseName is not null).ShouldBe(directed, code);
        }

        // Re-running the seeder must not duplicate rows.
        var before = await db.FeatureTypes.CountAsync();
        var linkKindsBefore = await db.LinkKinds.CountAsync();
        var relationTypesBefore = await db.ResLinkRelationTypes.CountAsync();

        // Sort order too, not only the count: the seeder derives it from a row's position in
        // the shipped list, so a second pass that moved one would mean the vocabulary's display
        // order depends on how many times the application has started.
        var relationOrderBefore = await db.ResLinkRelationTypes.AsNoTracking()
            .OrderBy(x => x.Code)
            .Select(x => new { x.Code, x.SortOrder })
            .ToListAsync();
        var featureTypeOrderBefore = await db.FeatureTypes.AsNoTracking()
            .OrderBy(x => x.Code)
            .Select(x => new { x.Code, x.SortOrder })
            .ToListAsync();

        await TaxonomySeeder.SeedAsync(db);
        (await db.FeatureTypes.CountAsync()).ShouldBe(before);
        (await db.LinkKinds.CountAsync()).ShouldBe(linkKindsBefore);
        (await db.ResLinkRelationTypes.CountAsync()).ShouldBe(relationTypesBefore);

        var relationOrderAfter = await db.ResLinkRelationTypes.AsNoTracking()
            .OrderBy(x => x.Code)
            .Select(x => new { x.Code, x.SortOrder })
            .ToListAsync();
        relationOrderAfter.ShouldBe(relationOrderBefore);

        // The same rule for feature types, which had no such assertion until the kinds a
        // cave-navigation device uploads into were appended: a code inserted mid-list keeps
        // its old number on an installation that already ran and takes a new one on a fresh
        // database, so the two disagree about the palette's order and nothing complains.
        var featureTypeOrderAfter = await db.FeatureTypes.AsNoTracking()
            .OrderBy(x => x.Code)
            .Select(x => new { x.Code, x.SortOrder })
            .ToListAsync();
        featureTypeOrderAfter.ShouldBe(featureTypeOrderBefore);

        // The landing kinds sort after every kind that shipped before them, in list order.
        // Anchored on the work area rather than on the building it once followed: the work area
        // was appended to the palette by other work and now stands between them, and an anchor
        // naming a kind with anything after it asserts the gap rather than the rule.
        var featureTypeByCode = featureTypeOrderAfter.ToDictionary(x => x.Code, x => x.SortOrder);
        var lastShippedKind = featureTypeByCode[FeatureTypeSeeds.WorkArea];
        featureTypeByCode["building"].ShouldBeLessThan(lastShippedKind);
        featureTypeByCode["cave_area"].ShouldBe(lastShippedKind + 10);
        featureTypeByCode["cave_place"].ShouldBe(lastShippedKind + 20);
        featureTypeByCode["surface_area"].ShouldBe(lastShippedKind + 30);

        // The trip roles were appended, so they sort after every code that shipped before them
        // and their own order matches the list. Appending is the whole reason they do: the
        // seeder never re-sorts a row it already inserted, so a code added in the middle would
        // take one sort order on a fresh database and a different one on an existing install.
        var byCode = relationOrderAfter.ToDictionary(x => x.Code, x => x.SortOrder);
        var lastShippedBefore = byCode["needs-clarification"];
        var tripRoles = relations.Where(r => r.Code.StartsWith("trip-", StringComparison.Ordinal)).ToList();
        tripRoles.Count.ShouldBe(10);
        var expected = lastShippedBefore;
        foreach (var (code, _) in tripRoles)
        {
            expected += 10;
            byCode[code].ShouldBe(expected, code);
        }

        // Everything appended since, chained in list order off the last trip role rather than
        // pinned to absolute numbers: the assertion is the append-only rule itself — each later
        // arrival sorts after every code that shipped before it, and keeps that place forever.
        string[] appended = ["text-of", "map-plan-of", "map-profile-of", "map-other-of", "map-station-point"];
        foreach (var code in appended)
        {
            expected += 10;
            byCode[code].ShouldBe(expected, code);
        }
    }

    [Fact]
    public async Task Seeding_backfills_a_schema_nobody_set_and_leaves_one_an_administrator_removed_alone()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var types = scope.ServiceProvider.GetRequiredService<DocumentTypeWriteService>();

        var permit = await db.DocumentTypes.SingleAsync(t => t.Code == "permit");
        permit.MetadataSchema.ShouldNotBeNull();
        var shipped = permit.MetadataSchema;

        // The administrator empties the schema box, which is how a kind is told it has none.
        // Going through the write service rather than writing the columns directly is the
        // point: this is the state a real edit leaves behind, version move included.
        await types.UpdateAsync(
            permit.Id,
            new DocumentTypeInput(permit.Code, permit.Name, permit.Description, permit.SortOrder, null));
        permit.MetadataSchema.ShouldBeNull();
        permit.MetadataSchemaVersion.ShouldBeGreaterThan(DocumentType.FirstSchemaVersion);

        // Restarting the API re-runs the seeder. The removal has to survive it — otherwise the
        // change is undone silently, and the shipped text is then published as the very
        // version that was meant to mean "this kind has no schema".
        await TaxonomySeeder.SeedAsync(db);

        var afterRestart = await db.DocumentTypes.AsNoTracking().SingleAsync(t => t.Id == permit.Id);
        afterRestart.MetadataSchema.ShouldBeNull();
        (await db.DocumentTypeSchemas.AsNoTracking()
            .AnyAsync(s => s.DocumentTypeId == permit.Id && s.Version == afterRestart.MetadataSchemaVersion))
            .ShouldBeFalse();

        // The positive twin: a kind whose schema was never set — no edit, so still on its
        // first version — is backfilled, which is what the backfill exists for. Putting the
        // row back the way it shipped is the same act, so the test also leaves nothing behind.
        permit.MetadataSchemaVersion = DocumentType.FirstSchemaVersion;
        await db.SaveChangesAsync();

        await TaxonomySeeder.SeedAsync(db);

        var restored = await db.DocumentTypes.AsNoTracking().SingleAsync(t => t.Id == permit.Id);
        restored.MetadataSchema.ShouldBe(shipped);
        restored.MetadataSchemaVersion.ShouldBe(DocumentType.FirstSchemaVersion);
    }

    [Fact]
    public async Task Insert_generates_uuid_v7_sets_timestamps_and_audits()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var cavingGroup = new CavingGroup { Name = $"Test CavingGroup {Guid.NewGuid():N}", Slug = $"test-{Guid.NewGuid():N}" };
        db.CavingGroups.Add(cavingGroup);
        await db.SaveChangesAsync();

        cavingGroup.Id.ShouldNotBe(Guid.Empty);
        cavingGroup.Id.ToString()[14].ShouldBe('7'); // uuid version nibble — must stay v7
        cavingGroup.CreatedAt.ShouldBeGreaterThan(DateTimeOffset.UnixEpoch);
        cavingGroup.UpdatedAt.ShouldBe(cavingGroup.CreatedAt);

        var audit = await db.AuditEntries
            .Where(a => a.EntityType == nameof(CavingGroup) && a.EntityId == cavingGroup.Id.ToString())
            .ToListAsync();
        audit.ShouldContain(a => a.Action == AuditActions.Created);

        cavingGroup.Description = "updated";
        await db.SaveChangesAsync();
        cavingGroup.UpdatedAt.ShouldBeGreaterThan(cavingGroup.CreatedAt);

        var updateAudit = await db.AuditEntries
            .Where(a => a.EntityType == nameof(CavingGroup) && a.EntityId == cavingGroup.Id.ToString() && a.Action == AuditActions.Updated)
            .SingleAsync();
        updateAudit.Changes.ShouldNotBeNull();
        updateAudit.Changes.ShouldContain("Description");
    }

    [Fact]
    public async Task An_edited_list_of_numbers_or_names_is_audited_as_its_values()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var cabinet = new Cabinet { Name = $"Audit cabinet {suffix}", DefaultTagIds = [3, 5] };
        var type = new FeatureType { Code = $"audit_{suffix}", Name = $"Audit type {suffix}", AcceptedGeometryClasses = [GeometryClass.Point] };
        db.Cabinets.Add(cabinet);
        db.Entry(cabinet).Property("Path").CurrentValue = new LTree($"c{suffix}"); // a root cabinet
        db.FeatureTypes.Add(type);
        await db.SaveChangesAsync();

        cabinet.DefaultTagIds = [3, 5, 8];
        type.AcceptedGeometryClasses = [GeometryClass.Point, GeometryClass.MultiPolygon];
        await db.SaveChangesAsync();

        async Task<JsonElement> ChangeAsync(string entityType, string entityId, string property)
        {
            var row = await db.AuditEntries
                .Where(a => a.EntityType == entityType && a.EntityId == entityId && a.Action == AuditActions.Updated)
                .SingleAsync();
            return JsonDocument.Parse(row.Changes!).RootElement.GetProperty(property);
        }

        var tags = await ChangeAsync(nameof(Cabinet), cabinet.Id.ToString(), nameof(Cabinet.DefaultTagIds));
        tags.GetProperty("old").GetString().ShouldBe("3,5");
        tags.GetProperty("new").GetString().ShouldBe("3,5,8");

        var classes = await ChangeAsync(nameof(FeatureType), type.Id.ToString(), nameof(FeatureType.AcceptedGeometryClasses));
        classes.GetProperty("old").GetString().ShouldBe("point");
        classes.GetProperty("new").GetString().ShouldBe("point,multiPolygon");
    }

    [Fact]
    public async Task Feature_aggregate_persists_with_its_derived_state_and_one_audit_row()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var userId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"persist-{suffix}@t.local");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();

        var caveTypeId = await db.CaveTypes.Where(t => t.Code == "cave").Select(t => t.Id).SingleAsync();
        var feature = new Feature { Name = $"Persisted Cave {suffix}", OwnerUserId = userId };
        var cave = new Cave { CaveTypeId = caveTypeId, Region = "Bihor" };
        feature.Cave = cave;
        await writer.CreateCaveAsync(feature, cave, [], CancellationToken.None);
        await db.SaveChangesAsync();

        feature.Id.ToString()[14].ShouldBe('7'); // uuid version nibble — must stay v7
        feature.Kind.ShouldBe(FeatureKind.Cave);
        feature.Category.ShouldBe(FeatureCategory.Underground);
        cave.Id.ShouldBe(feature.Id); // shared primary key

        // Derived state the write service owns: the ancestor array is self-inclusive and the
        // closure carries the matching row, even for a root feature with no parents.
        var stored = await db.Features.AsNoTracking().SingleAsync(f => f.Id == feature.Id);
        stored.AncestorIds.ShouldBe(new[] { feature.Id });
        stored.IsProtectedEffective.ShouldBeFalse();
        stored.Properties.ShouldBe("{}");
        (await db.FeatureAncestors.AnyAsync(a => a.FeatureId == feature.Id && a.AncestorId == feature.Id))
            .ShouldBeTrue();

        // Supertype and subtype rows are edited together, so the aggregate audits as ONE row
        // under its kind-qualified type name.
        var key = feature.Id.ToString();
        var audit = await db.AuditEntries.Where(a => a.EntityId == key).ToListAsync();
        audit.Count.ShouldBe(1);
        var entry = audit[0];
        entry.Action.ShouldBe(AuditActions.Created);
        entry.EntityType.ShouldBe(FeatureAudit.TypeName(FeatureKind.Cave));
        entry.Changes.ShouldNotBeNull();
        entry.Changes.ShouldContain("Region"); // the subtype's columns are merged in
    }

    [Fact]
    public async Task A_cave_row_saved_without_its_feature_moves_the_feature_and_leaves_the_real_row_readable()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var userId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"touch-{suffix}@t.local");
        Guid id;
        DateTimeOffset createdUpdatedAt;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();
            var caveTypeId = await db.CaveTypes.Where(t => t.Code == "cave").Select(t => t.Id).SingleAsync();
            var feature = new Feature { Name = $"Touched Cave {suffix}", OwnerUserId = userId };
            var cave = new Cave { CaveTypeId = caveTypeId, Region = "Bihor" };
            feature.Cave = cave;
            await writer.CreateCaveAsync(feature, cave, [], CancellationToken.None);
            await db.SaveChangesAsync();
            id = feature.Id;
            createdUpdatedAt = feature.UpdatedAt;
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var cave = await db.Caves.SingleAsync(c => c.Id == id); // the feature row is not loaded
            cave.Region = "Alba";
            await db.SaveChangesAsync();

            // A read through the same context is handed the real row, not an empty stand-in.
            var feature = await db.Features.SingleAsync(f => f.Id == id);
            feature.Name.ShouldBe($"Touched Cave {suffix}");
            feature.Kind.ShouldBe(FeatureKind.Cave);
            feature.UpdatedAt.ShouldBeGreaterThan(createdUpdatedAt);

            // The edit audits as the cave's one row, and the touch's old value is the stored one.
            var updated = await db.AuditEntries
                .Where(a => a.EntityId == id.ToString() && a.Action == AuditActions.Updated)
                .SingleAsync();
            updated.EntityType.ShouldBe(FeatureAudit.TypeName(FeatureKind.Cave));
            var changes = JsonDocument.Parse(updated.Changes!).RootElement;
            changes.GetProperty(nameof(Cave.Region)).GetProperty("new").GetString().ShouldBe("Alba");
            // The touch is part of the same audit merge, and its old value is the one stored at
            // creation rather than year one, which is what an empty stand-in row would record.
            // Compared to the millisecond: the database keeps microseconds, the clock gave ticks.
            changes.TryGetProperty(nameof(Feature.UpdatedAt), out var touch).ShouldBeTrue(updated.Changes);
            touch.GetProperty("old").GetDateTimeOffset().ShouldBe(createdUpdatedAt, TimeSpan.FromMilliseconds(1));
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Features.AsNoTracking().SingleAsync(f => f.Id == id)).Name.ShouldBe($"Touched Cave {suffix}");
        }
    }

    public void Dispose() => factory.Dispose();
}
