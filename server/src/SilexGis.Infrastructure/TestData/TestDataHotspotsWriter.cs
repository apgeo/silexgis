// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.ResLinks;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// The busy spots of a run that are written rather than planned: a tag on a long list of caves,
/// trips and documents; one cave linked to more trips, documents, cavers and caves than a page
/// shows at once; and a web of relations of every kind between the run's things. It runs once the documents exist, so they can be among what is tagged and
/// linked. The busy caver is planned (<see cref="TestDataHotspots.WithBusyCaver"/>) and written
/// with the trips.
/// </summary>
public static class TestDataHotspotsWriter
{
    /// <summary>
    /// The relations the run adds between its things to reach its count. Those with a meaning
    /// of their own — a trip's role, a map's view, a pinned place, a transcription — are left to
    /// the parts that make such things, because a random pair would claim what is not so.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, int> AddedRelations = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["related-to"] = 30,
        ["documents"] = 20,
        [TestDataActivityExtrasWriter.RelationTypeCode] = 15,
        ["adjacent-to"] = 10,
        ["contains"] = 8,
        ["derived-from"] = 7,
        ["needs-clarification"] = 6,
        ["same-object"] = 4,
    };

    /// <summary>One link names at most this many of the busy cave's other ends, the cave itself taking the last place.</summary>
    private const int OthersPerLink = ResLinkRules.MaxMembers - 1;

    private const int LinksPerSave = 200;

    public static async Task WriteAsync(SilexGisDbContext db, TestDataSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        var documents = await ListedAsync(db, session, "documents", ct);
        await WriteBusyTagAsync(db, session, documents, ct);
        await WriteBusyCaveAsync(db, session, documents, ct);
        await WriteRelationsAsync(db, session, documents, ct);
    }

    private static async Task WriteBusyTagAsync(SilexGisDbContext db, TestDataSession session, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var wanted = session.Profile.Hotspots.BusyTagItems;
        if (wanted <= 0)
        {
            return;
        }

        var name = session.Phrases.BusyTagName;
        var slug = Tag.Slugify(name);
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == slug, ct);
        if (tag is null)
        {
            tag = new Tag { Name = name, Slug = slug };
            db.Tags.Add(tag);
            await db.SaveChangesAsync(ct);
            session.Register(db, "tags", tag.Id);
            session.Count("tags");
        }

        var rng = TestDataRng.For(session.Profile.Seed, "hotspot:tag");
        var caves = session.Caves.OrderBy(c => c.Key).Select(c => c.Value).ToList();
        var trips = Trips(session);
        var split = TestDataHotspots.Split(wanted, [(40, caves.Count), (40, trips.Count), (20, documents.Count)]);
        foreach (var cave in TestDataHotspots.Take(rng, caves, split[0]))
        {
            db.Taggings.Add(new Tagging { TagId = tag.Id, FeatureId = cave, AddedBy = session.OwnerUserId });
        }

        foreach (var trip in TestDataHotspots.Take(rng, trips, split[1]))
        {
            db.Taggings.Add(new Tagging { TagId = tag.Id, EntityType = AttachedEntityType.TripLog, EntityId = trip, AddedBy = session.OwnerUserId });
        }

        foreach (var document in TestDataHotspots.Take(rng, documents, split[2]))
        {
            db.Taggings.Add(new Tagging { TagId = tag.Id, EntityType = AttachedEntityType.Document, EntityId = document, AddedBy = session.OwnerUserId });
        }

        session.Count("busyTagItems", split.Sum());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The cave most trips went to, linked to its own trips, photographs and neighbours first and
    /// to others after them, in links of at most a hundred ends: the trips as documenting it, its
    /// documents likewise, the cavers who know it, and the caves explored with it.
    /// </summary>
    private static async Task WriteBusyCaveAsync(SilexGisDbContext db, TestDataSession session, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var wanted = session.Profile.Hotspots.BusyCaveLinks;
        if (wanted <= 0 || TestDataHotspots.BusyCave(session.Plan, session.Caves.ContainsKey) is not { } index)
        {
            return;
        }

        var cave = session.Caves[index];
        var plan = session.Plan;
        var rng = TestDataRng.For(session.Profile.Seed, "hotspot:cave");

        // Its own first, the rest of the run after them, each part in a seeded order.
        var trips = Ordered(rng,
            plan.Activity.Trips.Where(t => !t.Deleted && t.CaveIndices.Contains(index) && session.Trips.ContainsKey(t.Index)).Select(t => session.Trips[t.Index]).ToList(),
            Trips(session));
        var docs = Ordered(rng, session.CavePhotos.Where(p => p.Cave == index).Select(p => p.Document).ToList(), documents);
        var cavers = Ordered(rng,
            plan.Activity.Trips.Where(t => t.CaveIndices.Contains(index)).SelectMany(t => t.Members).Select(m => m.CaverIndex).Where(session.Cavers.ContainsKey).Select(c => session.Cavers[c]).ToList(),
            [.. session.Cavers.OrderBy(c => c.Key).Select(c => c.Value)]);
        var region = plan.Caves[index].RegionCode;
        var neighbours = Ordered(rng,
            plan.Caves.Where(c => c.Index != index && c.RegionCode == region && session.Caves.ContainsKey(c.Index)).Select(c => session.Caves[c.Index]).ToList(),
            [.. session.Caves.Where(c => c.Key != index).OrderBy(c => c.Key).Select(c => c.Value)]);

        var split = TestDataHotspots.Split(wanted, [(60, trips.Count), (15, docs.Count), (15, cavers.Count), (10, neighbours.Count)]);
        var relations = await RelationIdsAsync(db, ct);
        var owner = session.OwnerUserId;
        Chunks(trips.Take(split[0]), id => Entity(AttachedEntityType.TripLog, id), relations["documents"], true, session.Phrases.TripsInCaveNote);
        Chunks(docs.Take(split[1]), id => Entity(AttachedEntityType.Document, id), relations["documents"], true, session.Phrases.CaveDocumentsNote);
        Chunks(cavers.Take(split[2]), id => Entity(AttachedEntityType.Caver, id), relations["related-to"], false, session.Phrases.CaversOfCaveNote);
        Chunks(neighbours.Take(split[3]), Feature, relations[TestDataActivityExtrasWriter.RelationTypeCode], false, session.Phrases.CavesNearNote);
        session.Count("busyCaveLinks", split.Sum());
        await session.SaveAndRegisterAsync(db, ct);

        void Chunks(IEnumerable<Guid> others, Func<Guid, ResLinkMember> member, long relation, bool directed, string description)
        {
            foreach (var chunk in others.Chunk(OthersPerLink))
            {
                var head = Feature(cave);
                head.IsMain = directed;
                AddLink(db, owner, relation, description, [head, .. chunk.Select(member)]);
            }
        }
    }

    /// <summary>
    /// The profile's count of relations between the run's things, of two to twelve ends each:
    /// caves, massifs and their areas, trips, documents, cavers, clubs, their shelves and the
    /// camps, mixed as people link them.
    /// </summary>
    private static async Task WriteRelationsAsync(SilexGisDbContext db, TestDataSession session, IReadOnlyList<Guid> documents, CancellationToken ct)
    {
        var wanted = session.Profile.Hotspots.ResourceLinks;
        if (wanted <= 0)
        {
            return;
        }

        var kinds = new List<IReadOnlyList<ResLinkMember>>
        {
            session.Caves.OrderBy(c => c.Key).Select(c => Feature(c.Value)).ToList(),
            session.Massifs.OrderBy(m => m.Key, StringComparer.Ordinal).SelectMany(m => session.SubAreas.GetValueOrDefault(m.Key, []).Prepend(m.Value)).Select(Feature).ToList(),
            Trips(session).Select(id => Entity(AttachedEntityType.TripLog, id)).ToList(),
            documents.Select(id => Entity(AttachedEntityType.Document, id)).ToList(),
            session.Cavers.OrderBy(c => c.Key).Select(c => Entity(AttachedEntityType.Caver, c.Value)).ToList(),
            session.Clubs.OrderBy(c => c.Key).Select(c => Entity(AttachedEntityType.CavingGroup, c.Value)).ToList(),
            session.ClubCabinets.OrderBy(c => c.Key).Select(c => Entity(AttachedEntityType.Cabinet, c.Value)).ToList(),
            session.Expeditions.OrderBy(e => e.Key).Select(e => Entity(AttachedEntityType.Expedition, e.Value)).ToList(),
        };
        var weights = new[] { 30, 5, 25, 20, 10, 3, 3, 4 };
        var pool = kinds.Select((k, i) => (Kind: k, Weight: weights[i])).Where(k => k.Kind.Count > 0).ToList();
        if (pool.Sum(k => k.Kind.Count) < 2)
        {
            return;
        }

        var weighting = pool.Select((k, i) => (i, k.Weight)).ToDictionary(x => x.i.ToString(CultureInfo.InvariantCulture), x => x.Weight);
        var relations = await RelationIdsAsync(db, ct);
        var directed = await db.ResLinkRelationTypes.AsNoTracking().Where(r => AddedRelations.Keys.Contains(r.Code)).ToDictionaryAsync(r => r.Code, r => r.Directed, ct);
        var types = AddedRelations.Where(r => relations.ContainsKey(r.Key)).ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        var owner = session.OwnerUserId;
        for (var n = 0; n < wanted; n++)
        {
            var rng = TestDataRng.For(session.Profile.Seed, "hotspot:relation", n);
            var code = rng.Weighted(types);
            var size = rng.Chance(0.7) ? rng.Between(2, 4) : rng.Between(5, 12);
            var members = new List<ResLinkMember>();
            var seen = new HashSet<(Guid?, AttachedEntityType?, Guid?)>();
            for (var attempt = 0; members.Count < size && attempt < size * 4; attempt++)
            {
                var kind = pool[int.Parse(rng.Weighted(weighting), CultureInfo.InvariantCulture)].Kind;
                var pick = rng.Pick(kind);
                if (seen.Add((pick.FeatureId, pick.EntityType, pick.EntityId)))
                {
                    members.Add(new ResLinkMember { FeatureId = pick.FeatureId, EntityType = pick.EntityType, EntityId = pick.EntityId, AnchorKind = AnchorKind.Whole });
                }
            }

            if (members.Count < 2)
            {
                continue;
            }

            members[0].IsMain = directed.GetValueOrDefault(code);
            AddLink(db, owner, relations[code], null, members);
            if ((n + 1) % LinksPerSave == 0)
            {
                await session.SaveAndRegisterAsync(db, ct);
            }
        }

        await session.SaveAndRegisterAsync(db, ct);
    }

    private static void AddLink(SilexGisDbContext db, Guid owner, long relation, string? description, IReadOnlyList<ResLinkMember> members)
    {
        var link = new ResLink { ShortCode = ResLinkRules.NewShortCode(), RelationTypeId = relation, CreatedBy = owner, Description = description };
        db.ResLinks.Add(link);
        for (var m = 0; m < members.Count; m++)
        {
            members[m].ResLinkId = link.Id;
            members[m].SortOrder = m;
            db.ResLinkMembers.Add(members[m]);
        }
    }

    /// <summary>The run's trips that were written and are not in the bin, in plan order.</summary>
    private static List<Guid> Trips(TestDataSession session) =>
        [.. session.Plan.Activity.Trips.Where(t => !t.Deleted && session.Trips.ContainsKey(t.Index)).Select(t => session.Trips[t.Index])];

    /// <summary><paramref name="first"/> in a seeded order, then the rest of <paramref name="all"/> in a seeded order, each once.</summary>
    private static List<Guid> Ordered(TestDataRng rng, IReadOnlyList<Guid> first, IReadOnlyList<Guid> all)
    {
        var own = TestDataHotspots.Take(rng, first.Distinct().ToList(), int.MaxValue);
        var taken = own.ToHashSet();
        var rest = all.Where(id => !taken.Contains(id)).Distinct().ToList();
        return [.. own, .. TestDataHotspots.Take(rng, rest, int.MaxValue)];
    }

    private static async Task<List<Guid>> ListedAsync(SilexGisDbContext db, TestDataSession session, string table, CancellationToken ct) =>
        [.. (await db.TestDataRows.AsNoTracking().Where(r => r.RunId == session.RunId && r.TableName == table).OrderBy(r => r.Sequence).Select(r => r.RowId).ToListAsync(ct))
            .Select(id => Guid.Parse(id, CultureInfo.InvariantCulture))];

    private static Task<Dictionary<string, long>> RelationIdsAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.ResLinkRelationTypes.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Id, StringComparer.Ordinal, ct);

    private static ResLinkMember Feature(Guid id) => new() { FeatureId = id, AnchorKind = AnchorKind.Whole };

    private static ResLinkMember Entity(AttachedEntityType type, Guid id) => new() { EntityType = type, EntityId = id, AnchorKind = AnchorKind.Whole };
}
