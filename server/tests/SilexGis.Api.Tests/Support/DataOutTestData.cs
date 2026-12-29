// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Rows of a repository's data going out written straight into the tables, as no route, no build and no
/// reading made them: an outside address with its events and deliveries, a share of a publication with its
/// files and the caves it was confirmed for, what a reading of a published survey left (its state, the
/// people, the sessions and who took part), a station's binding, and a model slot whose stations carry the
/// entrance and continuation flags. For tests of what reads these rows, written before — or apart from —
/// what makes them.
/// </summary>
/// <remarks>
/// Each method adds to the context and saves, so the rows are there when it returns. Nothing here checks
/// the rules the application holds; a test that needs a row the application would refuse can make it.
/// Publications and releases come from <see cref="PublishingTestData"/>.
/// </remarks>
public static class DataOutTestData
{
    /// <summary>
    /// An outside address. With <paramref name="cavingGroupId"/> it belongs to that club; without, to the
    /// whole installation. Its secret is a placeholder, not a protected value: nothing here sends.
    /// </summary>
    public static async Task<PipelineWebhookEndpoint> EndpointAsync(
        SilexGisDbContext db,
        string key,
        Guid? cavingGroupId = null,
        Guid? createdBy = null,
        bool protectedCaves = false,
        bool active = true,
        string url = "https://hooks.invalid/silexgis")
    {
        var endpoint = new PipelineWebhookEndpoint
        {
            Key = key,
            Name = "Invented address " + key,
            Url = url,
            ProtectedSecret = "invented-protected-secret",
            Scope = cavingGroupId is null ? PipelineWebhookScope.Installation : PipelineWebhookScope.Club,
            CavingGroupId = cavingGroupId,
            ProtectedCaves = protectedCaves,
            Active = active,
            CreatedBy = createdBy,
            UpdatedBy = createdBy,
        };
        db.PipelineWebhookEndpoints.Add(endpoint);
        await db.SaveChangesAsync();
        return endpoint;
    }

    /// <summary>An event of the link, not yet routed unless <paramref name="routed"/>, with the facts given as JSON.</summary>
    public static async Task<PipelineEvent> EventAsync(
        SilexGisDbContext db,
        Guid projectId,
        string type = PipelineEventTypes.ReleasePublished,
        string facts = "{}",
        bool routed = false)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new PipelineEvent
        {
            PipelineProjectId = projectId,
            Type = type,
            Facts = facts,
            CreatedAt = now,
            RoutedAt = routed ? now : null,
        };
        db.PipelineEvents.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    /// <summary>A test message to one outside address: it names the address and no link.</summary>
    public static async Task<PipelineEvent> PingAsync(SilexGisDbContext db, PipelineWebhookEndpoint endpoint)
    {
        var row = new PipelineEvent
        {
            Type = PipelineEventTypes.Ping,
            EndpointId = endpoint.Id,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.PipelineEvents.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    /// <summary>A delivery of <paramref name="pipelineEvent"/> to <paramref name="endpoint"/>, due now.</summary>
    public static async Task<PipelineWebhookDelivery> DeliveryAsync(
        SilexGisDbContext db,
        PipelineEvent pipelineEvent,
        PipelineWebhookEndpoint endpoint,
        PipelineWebhookDeliveryStatus status = PipelineWebhookDeliveryStatus.Pending)
    {
        var now = DateTimeOffset.UtcNow;
        var delivery = new PipelineWebhookDelivery
        {
            PipelineEventId = pipelineEvent.Id,
            PipelineWebhookEndpointId = endpoint.Id,
            Status = status,
            NotBefore = now,
            CreatedAt = now,
            FinishedAt = status == PipelineWebhookDeliveryStatus.Pending ? null : now,
        };
        db.PipelineWebhookDeliveries.Add(delivery);
        await db.SaveChangesAsync();
        return delivery;
    }

    /// <summary>
    /// A share of <paramref name="publication"/>'s link with one item per file named, confirmed for
    /// <paramref name="coveredCaves"/> (the publication's when left out). With <paramref name="openedBy"/>
    /// it is open to the public; without, it waits for a full administrator. Answers the share and the
    /// token whose hash it stores, so a test can call the public route with it.
    /// </summary>
    public static async Task<(PipelineShare Share, string Token)> ShareAsync(
        SilexGisDbContext db,
        PipelinePublication publication,
        Guid? createdBy,
        IReadOnlyList<(string TargetId, string OutputId)> files,
        Guid? openedBy = null,
        Guid[]? coveredCaves = null,
        DateTimeOffset? expiresAt = null,
        bool pinned = false)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var now = DateTimeOffset.UtcNow;
        var linked = coveredCaves ?? publication.CoveredCaves;
        var made = await db.PipelineReleases.AsNoTracking().Where(r => r.Id == publication.PipelineReleaseId).Select(r => r.CoveredCaves).SingleAsync();
        var share = new PipelineShare
        {
            PipelineProjectId = publication.PipelineProjectId,
            TokenHash = HashOf(token),
            TokenProtected = "invented-protected-token",
            Title = "Invented share",
            CoveredCaves = linked,
            HeldCaves = [.. publication.CoveredCaves.Union(made).Except(linked)],
            OpenedBy = openedBy,
            OpenedAt = openedBy is null ? null : now,
            ExpiresAt = expiresAt,
            CreatedBy = createdBy,
        };
        db.PipelineShares.Add(share);

        // An opened share records what its opener looked at: the file of each item in this publication.
        var looked = openedBy is null
            ? new Dictionary<(string TargetId, string OutputId), string>()
            : await db.PipelineReleaseOutputs.AsNoTracking()
                .Where(o => o.PipelineReleaseId == publication.PipelineReleaseId && o.Part == 0)
                .ToDictionaryAsync(o => (o.TargetId, o.OutputId), o => o.Sha256);
        short position = 0;
        foreach (var (targetId, outputId) in files)
        {
            db.PipelineShareItems.Add(new PipelineShareItem
            {
                PipelineShareId = share.Id,
                Slug = $"{targetId}-{outputId}",
                Position = position++,
                TargetId = targetId,
                OutputId = outputId,
                PipelinePublicationId = pinned ? publication.Id : null,
                OpenedSha256 = looked.GetValueOrDefault((targetId, outputId)),
            });
        }

        await db.SaveChangesAsync();
        return (share, token);
    }

    /// <summary>The hash of a share's token, as the share stores it and the public routes look it up.</summary>
    public static string HashOf(string token) => PipelineShareRules.TokenHash(token);

    /// <summary>The rows <see cref="EvidenceAsync"/> wrote.</summary>
    /// <param name="State">The target's reading state.</param>
    /// <param name="Person">A name the survey gives.</param>
    /// <param name="Session">A survey session, with <see cref="Person"/> on its team.</param>
    public sealed record Evidence(PipelineDataState State, PipelineSurveyPerson Person, PipelineSurveySession Session);

    /// <summary>
    /// What a reading of <paramref name="publication"/>'s data for one target leaves: the target allowed
    /// and ready, one person and one session with that person on its topo team, both present and open.
    /// </summary>
    public static async Task<Evidence> EvidenceAsync(
        SilexGisDbContext db,
        PipelinePublication publication,
        string targetId,
        Guid? allowedBy,
        string given = "Ion",
        string surname = "A.",
        DateOnly? topoDate = null)
    {
        var now = DateTimeOffset.UtcNow;
        var state = await db.PipelineDataStates.SingleOrDefaultAsync(
            s => s.PipelineProjectId == publication.PipelineProjectId && s.TargetId == targetId);
        if (state is null)
        {
            state = new PipelineDataState { PipelineProjectId = publication.PipelineProjectId, TargetId = targetId };
            db.PipelineDataStates.Add(state);
        }

        state.Status = PipelineDataStatus.Ready;
        state.AllowedBy = allowedBy;
        state.AllowedAt = now;
        state.PipelinePublicationId = publication.Id;
        state.Sha256 = new string('e', 64);
        state.ReadAt = now;
        state.Counts = """{"people":1,"sessions":1}""";

        var person = new PipelineSurveyPerson
        {
            PipelineProjectId = publication.PipelineProjectId,
            NameKey = $"{given} {surname}".ToLowerInvariant(),
            Given = given,
            Surname = surname,
            Present = true,
        };
        db.PipelineSurveyPeople.Add(person);
        var session = new PipelineSurveySession
        {
            PipelineProjectId = publication.PipelineProjectId,
            TargetId = targetId,
            SessionKey = $"invented.survey|{topoDate ?? new DateOnly(2024, 8, 3):yyyy-MM-dd}",
            SurveyFullName = "invented.survey",
            SurveyTitle = "Invented survey",
            TopoDate = topoDate ?? new DateOnly(2024, 8, 3),
            LengthM = 123.45m,
            Present = true,
        };
        db.PipelineSurveySessions.Add(session);
        db.PipelineSurveySessionPeople.Add(new PipelineSurveySessionPerson
        {
            PipelineSurveySessionId = session.Id,
            PipelineSurveyPersonId = person.Id,
            Role = PipelineSessionRole.Topo,
        });
        await db.SaveChangesAsync();
        return new Evidence(state, person, session);
    }

    /// <summary>A station of the link's survey for one target, open, or bound to <paramref name="featureId"/>.</summary>
    public static async Task<PipelineStationBinding> StationAsync(
        SilexGisDbContext db,
        Guid projectId,
        string targetId,
        string stationName,
        PipelineStationKind kind = PipelineStationKind.Entrance,
        Guid? featureId = null,
        Guid? decidedBy = null)
    {
        var binding = new PipelineStationBinding
        {
            PipelineProjectId = projectId,
            TargetId = targetId,
            Kind = kind,
            StationName = stationName,
            FeatureId = featureId,
            State = featureId is null ? PipelineEvidenceState.Open : PipelineEvidenceState.Bound,
            DecidedBy = featureId is null ? null : decidedBy,
            DecidedAt = featureId is null ? null : DateTimeOffset.UtcNow,
            Present = true,
        };
        db.PipelineStationBindings.Add(binding);
        await db.SaveChangesAsync();
        return binding;
    }

    /// <summary>
    /// A survey model of <paramref name="caveFeatureId"/> held by a model slot of the link, whose stations
    /// are <c>ent.1</c> (an entrance), <c>lead.1</c> (a continuation) and an unnamed continuation, near
    /// <paramref name="near"/> (longitude, latitude) — the stations a reading of entrances and leads finds.
    /// </summary>
    public static async Task<(SurveyModel Model, PipelineSlot Slot)> FlaggedModelSlotAsync(
        SilexGisDbContext db,
        Guid projectId,
        Guid caveFeatureId,
        Guid ownerId,
        string targetId,
        string outputId,
        (double Longitude, double Latitude) near,
        PipelineRelease? lastRelease = null,
        PipelinePublication? lastPublication = null)
    {
        var file = ConformanceSeeds.File(db, ownerId, FileKind.Survey, "lox");
        var model = new SurveyModel
        {
            CaveFeatureId = caveFeatureId,
            Name = "Invented flagged model",
            FileId = file.Id,
            Format = SurveyModelFormat.Lox,
        };
        db.SurveyModels.Add(model);
        await db.SaveChangesAsync();

        Point At(double east, double north, double altitude) =>
            new(new CoordinateZ(near.Longitude + east, near.Latitude + north, altitude)) { SRID = 4326 };

        db.SurveyStations.AddRange(
            new SurveyStation
            {
                SurveyModelId = model.Id,
                Name = "ent.1",
                Position = At(0, 0, 1000),
                Flags = SurveyStationFlags.Entrance | SurveyStationFlags.Surface,
            },
            new SurveyStation
            {
                SurveyModelId = model.Id,
                Name = "lead.1",
                Position = At(0.0002, 0.0001, 980),
                Flags = SurveyStationFlags.Continuation | SurveyStationFlags.Underground,
            },
            new SurveyStation
            {
                SurveyModelId = model.Id,
                Name = "anonymous.1",
                Position = At(0.0003, 0.0002, 975),
                Flags = SurveyStationFlags.Continuation | SurveyStationFlags.Underground | SurveyStationFlags.Anonymous,
            },
            new SurveyStation
            {
                SurveyModelId = model.Id,
                Name = "plain.1",
                Position = At(0.0001, 0.0001, 990),
                Flags = SurveyStationFlags.Underground,
            });
        await db.SaveChangesAsync();

        var slot = await PublishingTestData.SlotAsync(
            db, projectId, caveFeatureId, targetId, outputId, PipelineSlotRole.Model, model.Id, lastRelease, lastPublication);
        return (model, slot);
    }
}
