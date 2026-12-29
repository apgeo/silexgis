// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Idempotent seed of the lookup taxonomies. Matches by Code — never
/// overwrites admin edits; inserts missing rows and backfills fields
/// that are still null (e.g. feature-type properties schemas).
/// </summary>
public static class TaxonomySeeder
{
    public static async Task SeedAsync(SilexGisDbContext db, CancellationToken ct = default)
    {
        await SeedSetAsync(db.CaveTypes, static (c, n) => new CaveType { Code = c, Name = n }, ct, CaveTypes);
        await SeedSetAsync(db.EntranceTypes, static (c, n) => new EntranceType { Code = c, Name = n }, ct, EntranceTypes);
        await SeedSetAsync(db.RockTypes, static (c, n) => new RockType { Code = c, Name = n }, ct, RockTypes);

        await SeedTripTypesAsync(db, ct);
        await SeedTripParticipantRolesAsync(db, ct);
        await SeedExpeditionRosterRolesAsync(db, ct);
        await SeedLinkKindsAsync(db, ct);
        await SeedResLinkRelationTypesAsync(db, ct);
        await SeedFeatureTypesAsync(db, ct);
        await SeedDocumentTypesAsync(db, ct);

        await db.SaveChangesAsync(ct);
    }

    // The simple shipped lists. A row's display order is its position here, and an existing row is
    // never re-sorted, so a new code goes at the end of its list.
    public static IReadOnlyList<(string Code, string Name)> CaveTypes { get; } =
    [
        ("cave", "Cave"),
        ("pit", "Pit / Aven"),
        (CaveTypeSeeds.SpringCave, "Spring cave"),
        ("mine", "Mine / Artificial cavity"),
        ("rock_shelter", "Rock shelter"),
    ];

    public static IReadOnlyList<(string Code, string Name)> EntranceTypes { get; } =
    [
        ("natural", "Natural"),
        ("excavated", "Excavated / Dug open"),
        ("artificial", "Artificial / Adit"),
        ("collapsed", "Collapsed"),
    ];

    public static IReadOnlyList<(string Code, string Name)> RockTypes { get; } =
    [
        ("limestone", "Limestone"),
        ("dolomite", "Dolomite"),
        ("marble", "Marble"),
        ("gypsum", "Gypsum"),
        ("salt", "Salt"),
        ("conglomerate", "Conglomerate"),
        ("sandstone", "Sandstone"),
        ("volcanic", "Volcanic rock"),
        ("other", "Other"),
    ];

    public static IReadOnlyList<(string Code, string Name, bool Locating)> LinkKinds { get; } =
    [
        ("associated_cave", "Associated cave", true),
        ("hydro_connection", "Hydrological connection", true),
        ("same_system", "Same cave system", true),
        ("related", "Related feature", true),
    ];

    /// <summary>
    /// Every feature kind's code in the order the seeder numbers them, retired codes included —
    /// a retired code is no longer written but still holds its place in the numbering.
    /// </summary>
    public static IReadOnlyList<string> FeatureTypeSeedOrder { get; } =
        [.. ShippedFeatureTypes().Select(x => x.Code)];

    private static async Task SeedSetAsync<T>(
        DbSet<T> set, Func<string, string, T> create, CancellationToken ct, IReadOnlyList<(string Code, string Name)> items)
        where T : TaxonomyBase
    {
        var existing = await set.Select(x => x.Code).ToHashSetAsync(ct);
        var sort = 0;
        foreach (var (code, name) in items)
        {
            sort += 10;
            if (!existing.Contains(code))
            {
                var entity = create(code, name);
                entity.SortOrder = sort;
                set.Add(entity);
            }
        }
    }

    // The purposes a trip may be recorded under. The rows come from the shared seed list so the
    // admin surface refusing to re-code or delete a shipped row and this insert can never
    // disagree about which codes those are.
    private static async Task SeedTripTypesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var existing = await db.TripTypes.ToDictionaryAsync(x => x.Code, ct);
        foreach (var (seed, position) in Domain.Trips.TripTypeSeeds.All.Select((s, i) => (s, i)))
        {
            var sort = ShippedVocabularyOrder.Of(position);
            var sections = TripTypeStarterSchemas.For(seed.Code);
            if (existing.TryGetValue(seed.Code, out var row))
            {
                foreach (var section in TripType.Sections)
                {
                    // Backfill a shipped schema only onto a section nobody has edited. A null
                    // schema is not proof that none was ever set: emptying the schema box is how
                    // an administrator says this section has none, and writing the shipped text
                    // back over that on the next restart would silently undo their change — and
                    // then publish the shipped text as the very version that was meant to mean
                    // "no schema". Every edit moves the version, so the version is what tells
                    // the two nulls apart.
                    if (row.SchemaOf(section) is null
                        && row.SchemaVersionOf(section) == TripType.FirstSchemaVersion)
                    {
                        row.SetInitialSchema(section, sections.Of(section));
                    }
                }
            }
            else
            {
                var added = new TripType { Code = seed.Code, Name = seed.Name, SortOrder = sort };
                foreach (var section in TripType.Sections)
                {
                    added.SetInitialSchema(section, sections.Of(section));
                }

                db.TripTypes.Add(added);
            }
        }

        // Identities are assigned by the database, so the history rows that reference them
        // cannot be built in the same pass.
        await db.SaveChangesAsync(ct);
        await PublishUnpublishedTripSchemasAsync(db, ct);
    }

    /// <summary>
    /// Makes sure every trip purpose's current section schemas exist in the schema history. A
    /// trip stamps the version it was validated against and is re-checked against that
    /// version's text, so a current schema missing from the history would leave those trips
    /// measured against a schema nobody can produce.
    /// </summary>
    private static async Task PublishUnpublishedTripSchemasAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var types = await db.TripTypes.AsNoTracking().ToListAsync(ct);
        if (types.Count == 0)
        {
            return;
        }

        var typeIds = types.Select(t => t.Id).ToList();
        var published = await db.TripTypeSchemas.AsNoTracking()
            .Where(s => typeIds.Contains(s.TripTypeId))
            .Select(s => new { s.TripTypeId, s.Section, s.Version })
            .ToListAsync(ct);
        var known = published.Select(p => (p.TripTypeId, p.Section, p.Version)).ToHashSet();

        foreach (var type in types)
        {
            foreach (var section in TripType.Sections)
            {
                if (type.SchemaOf(section) is not { } schema)
                {
                    continue;
                }

                if (known.Add((type.Id, section, type.SchemaVersionOf(section))))
                {
                    db.TripTypeSchemas.Add(new TripTypeSchema
                    {
                        TripTypeId = type.Id,
                        Section = section,
                        Version = type.SchemaVersionOf(section),
                        Schema = schema,
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // Locating is security-bearing (a locating link to a protected feature is redacted).
    // Everything defaults to locating = true; only kinds that provably carry no positional
    // information may ever be relaxed, by an administrator, audited.
    private static async Task SeedLinkKindsAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var items = LinkKinds;
        var existing = await db.LinkKinds.Select(x => x.Code).ToHashSetAsync(ct);
        var sort = 0;
        foreach (var (code, name, locating) in items)
        {
            sort += 10;
            if (!existing.Contains(code))
            {
                db.LinkKinds.Add(new LinkKind { Code = code, Name = name, Locating = locating, SortOrder = sort });
            }
        }
    }

    // What somebody did on a trip. The rows come from the shared seed list so the admin surface
    // refusing to re-code or delete a shipped row and this insert can never disagree about which
    // codes those are — and two of them are load-bearing rather than decorative: a roster with no
    // "participant" row could not record attendance at all, and "proposer" is what the right to
    // edit a proposed trip is about to be decided by.
    private static async Task SeedTripParticipantRolesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var existing = await db.TripParticipantRoles.Select(x => x.Code).ToHashSetAsync(ct);
        foreach (var (seed, position) in Domain.Trips.TripParticipantRoleSeeds.All.Select((s, i) => (s, i)))
        {
            var sort = ShippedVocabularyOrder.Of(position);
            if (!existing.Contains(seed.Code))
            {
                db.TripParticipantRoles.Add(new TripParticipantRole
                {
                    Code = seed.Code,
                    Name = seed.Name,
                    SortOrder = sort,
                });
            }
        }
    }

    // What somebody was at a camp as. A vocabulary of its own rather than the trip's, because
    // cooking and keeping the base camp are not jobs underground and would mean nothing offered on
    // a trip form. The rows come from the shared seed list so the admin surface refusing to
    // re-code or delete a shipped row and this insert can never disagree about which codes those
    // are — and one of them is load-bearing rather than decorative: a camp's roster with no
    // "member" row could not record that somebody was simply there.
    private static async Task SeedExpeditionRosterRolesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var existing = await db.ExpeditionRosterRoles.Select(x => x.Code).ToHashSetAsync(ct);
        foreach (var (seed, position) in Domain.Expeditions.ExpeditionRosterRoleSeeds.All.Select((s, i) => (s, i)))
        {
            var sort = ShippedVocabularyOrder.Of(position);
            if (!existing.Contains(seed.Code))
            {
                db.ExpeditionRosterRoles.Add(new ExpeditionRosterRole
                {
                    Code = seed.Code,
                    Name = seed.Name,
                    SortOrder = sort,
                });
            }
        }
    }

    // Directed is semantics-bearing: a directed relation requires exactly one main member
    // once a link has two or more, an undirected one forbids the marker. The rows come
    // from the shared seed list so the admin surface refusing to touch seeded codes and
    // this insert can never disagree about which codes those are.
    private static async Task SeedResLinkRelationTypesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var existing = await db.ResLinkRelationTypes.Select(x => x.Code).ToHashSetAsync(ct);
        foreach (var (seed, position) in Domain.ResLinks.ResLinkRelationTypeSeeds.All.Select((s, i) => (s, i)))
        {
            var sort = ShippedVocabularyOrder.Of(position);
            if (!existing.Contains(seed.Code))
            {
                db.ResLinkRelationTypes.Add(new ResLinkRelationType
                {
                    Code = seed.Code,
                    Name = seed.Name,
                    Directed = seed.Directed,
                    InverseName = seed.InverseName,
                    SortOrder = sort,
                });
            }
        }
    }

    /// <summary>
    /// The document kinds a club archive starts with, and the metadata schemas they carry.
    /// Same mechanism as feature kinds: a JSON schema over a jsonb bag, versioned, with the
    /// document stamping the version it validated against.
    /// </summary>
    private static async Task SeedDocumentTypesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        const string surveyReportSchema =
            """
            {"type":"object","properties":{
              "cave_name":{"type":"string","title":"Cave"},
              "surveyed_length_m":{"type":"number","title":"Surveyed length (m)","minimum":0},
              "grade":{"type":"string","title":"Survey grade","enum":["1","2","3","4","5","6","X"]}
            }}
            """;
        const string tripReportSchema =
            """
            {"type":"object","properties":{
              "participants":{"type":"integer","title":"Participants","minimum":1},
              "duration_hours":{"type":"number","title":"Duration (h)","minimum":0},
              "objective_reached":{"type":"boolean","title":"Objective reached"}
            }}
            """;
        const string permitSchema =
            """
            {"type":"object","properties":{
              "authority":{"type":"string","title":"Issuing authority"},
              "reference":{"type":"string","title":"Reference number"}
            }}
            """;

        // The shipped kinds and their order come from the shared seed list, so the write path
        // refusing to re-code one and this insert can never disagree about which codes those are.
        var schemas = new Dictionary<string, string>
        {
            ["survey_report"] = surveyReportSchema,
            ["trip_report"] = tripReportSchema,
            ["permit"] = permitSchema,
        };

        var existing = await db.DocumentTypes.ToDictionaryAsync(x => x.Code, ct);
        foreach (var (seed, position) in Domain.Documents.DocumentTypeSeeds.All.Select((s, i) => (s, i)))
        {
            var sort = ShippedVocabularyOrder.Of(position);
            var (code, name) = (seed.Code, seed.Name);
            var schema = schemas.GetValueOrDefault(code);
            if (existing.TryGetValue(code, out var row))
            {
                // Backfill a shipped schema only onto a kind nobody has edited. A null schema
                // is not proof that none was ever set: emptying the schema box is how an
                // administrator says this kind has none, and writing the shipped text back
                // over that on the next restart would silently undo their change — and then
                // publish the shipped text as the very schema version that was meant to mean
                // "no schema". Every edit moves the version, so the version is what tells the
                // two nulls apart.
                if (row.MetadataSchema is null && row.MetadataSchemaVersion == DocumentType.FirstSchemaVersion)
                {
                    row.MetadataSchema = schema;
                }
            }
            else
            {
                db.DocumentTypes.Add(new DocumentType
                {
                    Code = code,
                    Name = name,
                    SortOrder = sort,
                    MetadataSchema = schema,
                });
            }
        }

        // Identities are assigned by the database, so the history rows that reference them
        // cannot be built in the same pass.
        await db.SaveChangesAsync(ct);
        await PublishUnpublishedSchemasAsync(db, ct);
    }

    /// <summary>
    /// Makes sure every document type's current schema exists in the schema history. A
    /// document stamps the version it was validated against and is re-checked against that
    /// version's text, so a current schema missing from the history would leave those
    /// documents measured against a schema nobody can produce.
    /// </summary>
    private static async Task PublishUnpublishedSchemasAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var types = await db.DocumentTypes.AsNoTracking()
            .Where(t => t.MetadataSchema != null)
            .Select(t => new { t.Id, t.MetadataSchema, t.MetadataSchemaVersion })
            .ToListAsync(ct);
        if (types.Count == 0)
        {
            return;
        }

        var typeIds = types.Select(t => t.Id).ToList();
        var published = await db.DocumentTypeSchemas.AsNoTracking()
            .Where(s => typeIds.Contains(s.DocumentTypeId))
            .Select(s => new { s.DocumentTypeId, s.Version })
            .ToListAsync(ct);
        var known = published.Select(p => (p.DocumentTypeId, p.Version)).ToHashSet();

        foreach (var type in types)
        {
            if (known.Add((type.Id, type.MetadataSchemaVersion)))
            {
                db.DocumentTypeSchemas.Add(new DocumentTypeSchema
                {
                    DocumentTypeId = type.Id,
                    Version = type.MetadataSchemaVersion,
                    Schema = type.MetadataSchema!,
                });
            }
        }
    }

    /// <summary>
    /// Kinds that once shipped and no longer do. Their entries stay in the list below, because a
    /// row's sort order is its position there and removing one would renumber every kind after it
    /// on a fresh database while an existing one kept the old numbers. The seeder steps over them:
    /// it neither inserts one nor touches one an installation still has.
    /// <para>
    /// <c>pit</c> was a surface point kind that meant the same thing as the cave classification
    /// "Pit / Aven", so there were two pits. The migration that retired it deleted the row wherever
    /// no feature and no permission entry used it; where something did, the row stays as one of the
    /// installation's own kinds, editable and deletable like any other once its rows are retyped.
    /// </para>
    /// <para>Declared above the shipped set, which reads it while the class initialises.</para>
    /// </summary>
    private static readonly IReadOnlySet<string> RetiredFeatureTypeCodes =
        new HashSet<string>(StringComparer.Ordinal) { "pit" };

    /// <summary>
    /// The codes of the feature kinds this software ships, read off the same list the seeder
    /// writes from, so "is this kind one of ours" has one answer. A shipped kind keeps its code:
    /// behaviours resolve kinds by code, and installations exchange features under them.
    /// </summary>
    public static IReadOnlySet<string> ShippedFeatureTypeCodes { get; } =
        ShippedFeatureTypes().Select(x => x.Code)
            .Where(code => !RetiredFeatureTypeCodes.Contains(code))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The properties schema a shipped kind ships with, before any installation edits it.</summary>
    public static string? ShippedPropertiesSchema(string code) =>
        ShippedFeatureTypes().FirstOrDefault(x => x.Code == code).Schema;

    private static async Task SeedFeatureTypesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var items = ShippedFeatureTypes();
        var existing = await db.FeatureTypes.ToDictionaryAsync(x => x.Code, ct);
        var sort = 0;
        foreach (var (code, name, category, classes, requiresParent, protectedDisplay, symbol, schema) in items)
        {
            sort += 10;
            if (RetiredFeatureTypeCodes.Contains(code))
            {
                continue;
            }

            if (existing.TryGetValue(code, out var row))
            {
                // Backfill a schema only where none was ever set — a non-null value
                // may be an admin edit and is never overwritten.
                row.PropertiesSchema ??= schema;

                // Accepted geometry classes are widened, never narrowed. A kind that gains a
                // class here has gained it for a reason — features of that shape are now
                // expected — and leaving an already-seeded database on the old set would mean
                // the same install rejects a drawing a freshly-installed one accepts, with the
                // tests all passing because they build their database from empty. Narrowing is
                // not done, because a class already in use would start refusing its own stored
                // rows on the next edit.
                var widened = row.AcceptedGeometryClasses.Union(classes).ToArray();
                if (widened.Length != row.AcceptedGeometryClasses.Length)
                {
                    row.AcceptedGeometryClasses = widened;
                }
            }
            else
            {
                db.FeatureTypes.Add(new FeatureType
                {
                    Code = code,
                    Name = name,
                    Category = category,
                    AcceptedGeometryClasses = classes,
                    RequiresParent = requiresParent,
                    ProtectedDisplay = protectedDisplay,
                    SymbolFile = symbol,
                    SortOrder = sort,
                    PropertiesSchema = schema,
                    BoundKind = code == FeatureTypeSeeds.Cave ? FeatureKind.Cave : FeatureKind.Generic,
                });
            }
        }
    }

    private static (string Code, string Name, FeatureCategory Category, GeometryClass[] Classes,
        bool RequiresParent, ProtectedDisplay Protected, string? Symbol, string? Schema)[] ShippedFeatureTypes()
    {
        // Typed-properties JSON schemas (minimal subset: object with string/number/
        // integer/boolean/enum properties). The client renders these as extra form
        // fields; the values live in features.properties (jsonb).
        const string sinkholeSchema =
            """
            {"type":"object","properties":{
              "depth_m":{"type":"number","title":"Depth (m)","minimum":0},
              "diameter_m":{"type":"number","title":"Diameter (m)","minimum":0}
            }}
            """;
        const string waterFlowSchema =
            """
            {"type":"object","properties":{
              "flow_kind":{"type":"string","title":"Flow kind","enum":["spring","sink","resurgence","intermittent"]},
              "temperature_c":{"type":"number","title":"Water temperature (°C)"}
            }}
            """;

        // A continuation is an open way on: the thing an exploring club chases across years, and
        // the reason a trip's account of it is not enough on its own.
        //
        // The state belongs here, on the place, and not on the trip that named it. A continuation
        // outlives the trip that found it and is answered by a different trip, often years later;
        // held per trip, "is this one still open" would have as many answers as visits and no way
        // to tell which is current. A trip's link to it records what that trip saw — the state
        // records what is true now.
        //
        // The grade is how promising it looked, on the scale exploring clubs already keep their
        // question marks by, so a season can be planned from the register rather than from memory.
        const string continuationSchema =
            """
            {"type":"object","properties":{
              "state":{"type":"string","title":"State","enum":["open","checked","dead-end","continues"]},
              "grade":{"type":"string","title":"Promise","enum":["A","B","C","D"]},
              "note":{"type":"string","title":"What is left to do"}
            }}
            """;

        // Accepted geometry classes follow the legacy loose semantics: a kind accepts its
        // class plus the matching Multi* (imported multi-part features round-trip).
        GeometryClass[] point = [GeometryClass.Point, GeometryClass.MultiPoint];
        GeometryClass[] line = [GeometryClass.LineString, GeometryClass.MultiLineString];
        GeometryClass[] area = [GeometryClass.Polygon, GeometryClass.MultiPolygon];
        GeometryClass[] any =
        [
            GeometryClass.Point, GeometryClass.LineString, GeometryClass.Polygon,
            GeometryClass.MultiPoint, GeometryClass.MultiLineString, GeometryClass.MultiPolygon,
        ];

        // Symbol files reference the bundled legacy symbol set. Categories drive map-layer
        // separation and index partitioning; RequiresParent marks kinds meaningless outside
        // a containing feature (in-cave palette).
        const string cavePlaceSchema =
            """
            {"type":"object","properties":{
              "speleolocPci":{"type":"string","title":"Place code (PCI)"},
              "speleolocQcri":{"type":"string","title":"QR code reference (QCRI)"},
              "speleolocCaveLocalIndex":{"type":"string","title":"Cave local index"},
              "speleolocGeneralAreaIdentifier":{"type":"string","title":"General area identifier"},
              "speleolocDepthInCave":{"type":"number","title":"Depth in cave (m)"},
              "speleolocSchemaVersion":{"type":"integer","title":"Device schema version"}
            },"additionalProperties":false}
            """;

        const string surfaceAreaSchema =
            """
            {"type":"object","properties":{
              "speleolocGeneralAreaIdentifier":{"type":"string","title":"General area identifier"},
              "speleolocSchemaVersion":{"type":"integer","title":"Device schema version"}
            },"additionalProperties":false}
            """;

        // The keys something other than a person already writes into a cave's bag, declared so a
        // club's own fields sit beside them and the bag is validated rather than read blind. Open -
        // no "additionalProperties": false - because caves imported or synced before this schema
        // existed carry whatever their source sent, and a closed schema would refuse every one of
        // them on its next edit. Each key is declared with the JSON type its writer emits, which a
        // test holds against the writers themselves, and marked read-only so the cave form leaves
        // it alone: a catalogue code or a device index is the source's, not the reader's, to edit.
        //
        // None of them is locating, and none may ever be: the bag goes out unfiltered to every
        // reader of the row, on the share path too. The locality and the altitude the catalogue
        // publishes go to the cave's redacted columns instead, never here.
        const string caveSchema =
            """
            {"type":"object","properties":{
              "speologieId":{"type":"string","title":"Catalogue id","readOnly":true},
              "speologieSlug":{"type":"string","title":"Catalogue slug","readOnly":true},
              "speologieUrl":{"type":"string","title":"Catalogue page","readOnly":true},
              "speologieJudet":{"type":"string","title":"Catalogue county code","readOnly":true},
              "speologieNrHidro":{"type":"string","title":"Catalogue hydrographic number","readOnly":true},
              "speologieBazinHidroId":{"type":"integer","title":"Catalogue basin id","readOnly":true},
              "speologieRoca":{"type":"string","title":"Catalogue rock code","readOnly":true},
              "speologieScufundabila":{"type":"boolean","title":"Catalogue: sump","readOnly":true},
              "speologieStiinta":{"type":"string","title":"Catalogue: scientific interest","readOnly":true},
              "speologieCodAp":{"type":"string","title":"Catalogue protected-area code","readOnly":true},
              "speologieDisparuta":{"type":"boolean","title":"Catalogue: vanished","readOnly":true},
              "speologieRetrievedAt":{"type":"string","title":"Read from the catalogue at","readOnly":true},
              "photoLibrarySource":{"type":"string","title":"Photo library","readOnly":true},
              "photoLibraryReference":{"type":"string","title":"Photo library reference","readOnly":true},
              "speleolocCaveLocalIndex":{"type":"string","title":"Cave local index","readOnly":true},
              "speleolocSchemaVersion":{"type":"integer","title":"Device schema version","readOnly":true}
            }}
            """;

        const ProtectedDisplay snap = ProtectedDisplay.SnapPoint;
        const ProtectedDisplay withhold = ProtectedDisplay.Withhold;

        return
        [
            // Surface palette (v1/v2 heritage)
            // A doline is a hollow with an outline, and its area, circularity and long axis are
            // the numbers karstology asks of one. Drawn as a point it can carry a typed diameter
            // and nothing else, so the kind accepts an outline as well as a marker: a survey that
            // has only a GPS fix still records a point, and one that has walked the rim records
            // the rim.
            (FeatureTypeSeeds.Sinkhole, "Sinkhole / Doline", FeatureCategory.Surface, [.. point, .. area], false, snap, "sinkhole.png", sinkholeSchema),
            // Retired - see RetiredFeatureTypeCodes. Kept in place for the numbering after it.
            ("pit", "Pit", FeatureCategory.Surface, point, false, snap, "pit.png", null),
            ("pitch", "Pitch", FeatureCategory.Surface, point, false, snap, "pitch.png", null),
            ("chimney", "Chimney", FeatureCategory.Surface, point, false, snap, "chimney.png", null),
            ("tunnel", "Tunnel", FeatureCategory.Surface, point, false, snap, "tunnel.png", null),
            ("lake", "Lake / Pond", FeatureCategory.Surface, any, false, snap, "lake.png", null),
            ("water_flow", "Spring / Water flow", FeatureCategory.Surface, point, false, snap, "water_flow.png", waterFlowSchema),
            (FeatureTypeSeeds.FractureLine, "Fracture line / Fault", FeatureCategory.Surface, line, false, snap, "fracture_line.png", null),
            ("peak", "Peak", FeatureCategory.Surface, point, false, snap, "peak.png", null),
            ("wall", "Wall / Crag", FeatureCategory.Surface, line, false, snap, "fracture_line.png", null),
            ("bivouac", "Bivouac", FeatureCategory.Surface, point, false, snap, "bivouac.png", null),
            (FeatureTypeSeeds.ExplorationPoint, "Exploration point", FeatureCategory.Surface, point, false, snap, "exploration_point.png", null),
            ("desobstruction", "Desobstruction", FeatureCategory.Surface, point, false, snap, "desobstruction.png", null),
            // By the shared constant rather than a literal: something else resolves this kind by
            // code and answers with an empty board if it is not found, which a rename here would
            // otherwise do silently.
            (FeatureTypeSeeds.Continuation, "Continuation", FeatureCategory.Surface, point, false, snap, "continuation.png", continuationSchema),
            ("calm", "Calm", FeatureCategory.Surface, point, false, snap, "calm.png", null),
            ("detritus", "Detritus", FeatureCategory.Surface, point, false, snap, "dedritus.png", null),
            ("driller", "Drilling point", FeatureCategory.Surface, point, false, snap, "driller.png", null),
            ("flag", "Flag / Marker", FeatureCategory.Surface, point, false, snap, "flag.png", null),
            ("generic", "Generic feature", FeatureCategory.Surface, any, false, snap, "generic_feature.png", null),
            ("arrow", "Arrow / Direction", FeatureCategory.Surface, line, false, snap, "arrows.png", null),

            // Underground palette (inside a cave — parent required)
            ("stalactite", "Stalactite / Speleothem", FeatureCategory.Underground, point, true, snap, "generic_feature.png", null),
            ("calcite_dome", "Calcite dome", FeatureCategory.Underground, point, true, snap, "generic_feature.png", null),
            ("cave_sector", "Cave sector", FeatureCategory.Underground, area, true, snap, "generic_feature.png", null),

            // Areas & groupings
            (FeatureTypeSeeds.KarstArea, "Karst area", FeatureCategory.Area, area, false, snap, null, null),
            (FeatureTypeSeeds.Massif, "Massif / Mountain", FeatureCategory.Area, area, false, snap, null, null),
            ("cave_system", "Cave system", FeatureCategory.Area, area, false, snap, null, null),

            // Structures
            ("building", "Building", FeatureCategory.Structure, [.. point, .. area], false, snap, null, null),

            // Appended, and it has to be, however much it belongs beside the other areas above.
            // Sort order is written on insert and never updated, so a code slotted mid-list takes
            // the number the row after it already holds on every database that has already been
            // seeded, while numbering one higher on a fresh one — two installations disagreeing
            // about the order of the palette, and a duplicate order deciding it arbitrarily.
            //
            // By the shared constant rather than a literal, for the reason the constant states:
            // the board that lists work areas resolves this kind by code and answers with an empty
            // list when it finds nothing, so a rename here would empty it in silence.
            (FeatureTypeSeeds.WorkArea, "Work area", FeatureCategory.Area, area, false, snap, null, null),

            // The shapes a cave-navigation device's data lands in. Appended at the end, and
            // every later addition must be too: sort orders are assigned in list order and
            // only when a row is inserted, so a code added in the middle would take one order
            // on a fresh database and a different one on an installation that already ran the
            // seeder — two installations would then disagree about the palette's order.
            //
            // An area and a place inside a cave are withheld rather than snapped for a caller
            // without exact view. A snapped point still says which hillside a cave is in, and
            // these rows exist in numbers: a scatter of them snapped to the same grid squares
            // outlines the cave whose position the protection was flipped to hide. The surface
            // area is a named grouping with no geometry of its own and gets the ordinary answer.
            ("cave_area", "Cave area", FeatureCategory.Underground, any, true, withhold, "generic_feature.png", null),
            ("cave_place", "Cave place", FeatureCategory.Underground, point, true, withhold, "generic_feature.png", cavePlaceSchema),
            ("surface_area", "Surface area", FeatureCategory.Area, any, false, snap, null, surfaceAreaSchema),

            // The type every cave carries, bound to the cave kind rather than to generic rows (the
            // seeder sets that on insert, and the migration that introduced it inserted it first,
            // at this same position, so it could give the type to the caves already stored). Its
            // display matches what the kind decides - a cave is snapped - and it is locked there,
            // though nothing reads it for a cave: display is decided by kind.
            (FeatureTypeSeeds.Cave, "Cave", FeatureCategory.Underground, point, false, snap, null, caveSchema),

            // A hill is an outline on the surface and nothing more, exactly like a massif.
            (FeatureTypeSeeds.Hill, "Hill", FeatureCategory.Area, area, false, snap, null, null),

            // A geological unit: one rock class's outline from a geology map, the ground an area's
            // statistics are split by. Its schema is built from the lithology vocabulary in code,
            // which stays the authority on which classes are karstifiable even after an
            // administrator edits the stored schema. Snapped like every other area kind.
            (FeatureTypeSeeds.GeologicalUnit, "Geological unit", FeatureCategory.Area, area, false, snap, null, Lithology.PropertiesSchemaJson()),

            // A structural reading: bedding, a joint, a fault plane, measured at one point on the
            // surface or in a cave. Linked to a cave, it inherits that cave's protection through the
            // ordinary hierarchy, and like every point kind it is snapped where its reader may not
            // place it exactly. It needs no parent: most readings are taken at outcrops.
            (FeatureTypeSeeds.StructuralMeasurement, "Structural measurement", FeatureCategory.Surface, point, false, snap, "fgdc_bedding_inclined.svg", StructuralMeasurement.PropertiesSchemaJson()),

            // A lineament is drawn as a line and carries how it was seen and how sure its reader
            // was; its direction is worked out from the line. Kept apart from the mapped fracture,
            // which is what a comparison against structure reads unless it is asked otherwise.
            (FeatureTypeSeeds.Lineament, "Lineament", FeatureCategory.Surface, line, false, snap, null, Lineament.PropertiesSchemaJson()),

            // A geophysical survey: the line it was measured along, and what was read off it. An
            // anomaly is a mark where only a place along the line is known and an outline where the
            // body was followed. The result files are attached to either as ordinary documents.
            (FeatureTypeSeeds.GeophysicalLine, "Geophysical survey line", FeatureCategory.Surface, line, false, snap, "fgdc_survey_station.svg", GeophysicalSurvey.LinePropertiesSchemaJson()),
            (FeatureTypeSeeds.GeophysicalAnomaly, "Geophysical anomaly", FeatureCategory.Surface, [.. point, .. area], false, snap, "qgis_question.svg", GeophysicalSurvey.AnomalyPropertiesSchemaJson()),
        ];
    }
}
