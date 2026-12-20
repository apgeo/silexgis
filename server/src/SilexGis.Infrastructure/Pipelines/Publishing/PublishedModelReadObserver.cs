// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Learns how the reading of a model a publication wrote went, and writes it into that publication's
/// result under the model's action: how many links to its stations name a station the new file no
/// longer has, or that the file could not be read — in which case the cave's current model may be
/// the one that failed, under a publication that says it was applied.
/// </summary>
/// <remarks>
/// A model no live slot names is somebody else's, and nothing is done. What follows a failed reading
/// for the people concerned — the notice, the pause of automatic publishing — is
/// <see cref="PublicationFollowUps.ModelReadAsync"/>'s, told here either way.
/// </remarks>
public sealed class PublishedModelReadObserver(SilexGisDbContext db, PublicationFollowUps followUps) : ISurveyModelReadObserver
{
    /// <summary>The result's member that counts station links lost.</summary>
    public const string StationLinksLostMember = "stationLinksLost";

    /// <summary>The result's member that says the model could not be read.</summary>
    public const string ReadingFailedMember = "readingFailed";

    public async Task ReadEndedAsync(Guid modelId, bool succeeded, CancellationToken ct)
    {
        var slot = await db.PipelineSlots
            .Where(s => s.RetiredAt == null && s.Role == PipelineSlotRole.Model && s.SurveyModelId == modelId)
            .OrderByDescending(s => s.UpdatedAt)
            .FirstOrDefaultAsync(ct);
        if (slot is null)
        {
            return;
        }

        if (slot.LastPublicationId is { } publicationId
            && await db.PipelinePublications.FirstOrDefaultAsync(p => p.Id == publicationId, ct) is { } publication)
        {
            var lost = succeeded ? await StationLinksLostAsync(modelId, ct) : 0;
            publication.Result = Noted(publication.Result, slot, modelId, succeeded, lost);
        }

        await followUps.ModelReadAsync(slot, succeeded, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// How many link members name a station of the model — one station, or either end of a range —
    /// that its reading no longer has.
    /// </summary>
    public async Task<int> StationLinksLostAsync(Guid modelId, CancellationToken ct)
    {
        var anchors = await db.ResLinkMembers.AsNoTracking()
            .Where(m => m.EntityType == AttachedEntityType.SurveyModel && m.EntityId == modelId
                && (m.AnchorKind == AnchorKind.ModelStation || m.AnchorKind == AnchorKind.ModelStationRange))
            .Select(m => new { m.AnchorKind, m.Anchor })
            .ToListAsync(ct);
        if (anchors.Count == 0)
        {
            return 0;
        }

        var stations = (await db.SurveyStations.AsNoTracking()
                .Where(s => s.SurveyModelId == modelId)
                .Select(s => s.Name)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        return anchors.Count(a => StationsOf(a.AnchorKind, a.Anchor).Any(name => !stations.Contains(name)));
    }

    private static IEnumerable<string> StationsOf(AnchorKind kind, string? anchor)
    {
        if (anchor is null)
        {
            yield break;
        }

        JsonObject? read;
        try
        {
            read = JsonNode.Parse(anchor) as JsonObject;
        }
        catch (JsonException)
        {
            read = null;
        }

        if (read is null)
        {
            yield break;
        }

        string[] members = kind == AnchorKind.ModelStation ? ["station"] : ["fromStation", "toStation"];
        foreach (var member in members)
        {
            if (read[member] is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrEmpty(name))
            {
                yield return name;
            }
        }
    }

    /// <summary>
    /// The result with the model's action noted: the action that names the model, else the one of
    /// the slot's target and output that writes a model. A result with no such action is left as it is.
    /// </summary>
    public static string Noted(string result, PipelineSlot slot, Guid modelId, bool succeeded, int stationLinksLost)
    {
        ArgumentNullException.ThrowIfNull(slot);
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(result) as JsonObject;
        }
        catch (JsonException)
        {
            return result;
        }

        if (root?["actions"] is not JsonArray actions)
        {
            return result;
        }

        var action = actions.OfType<JsonObject>().FirstOrDefault(a => Text(a, "entityId") == modelId.ToString())
            ?? actions.OfType<JsonObject>().FirstOrDefault(a =>
                Text(a, "role") == "model" && Text(a, "target") == slot.TargetId && Text(a, "output") == slot.OutputId);
        if (action is null)
        {
            return result;
        }

        if (succeeded)
        {
            action[StationLinksLostMember] = stationLinksLost;
            action.Remove(ReadingFailedMember);
        }
        else
        {
            action[ReadingFailedMember] = true;
            action.Remove(StationLinksLostMember);
        }

        return root.ToJsonString();
    }

    private static string? Text(JsonObject node, string member) =>
        node[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
