// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Trips;

/// <summary>
/// What a reader of a trip or a club event is told about its invitations. One home, asked by the
/// invitation list and by the change history of the same trip or event, so the two cannot come to
/// different answers about the same row.
/// </summary>
/// <remarks>
/// Whoever may read the trip or event is the audience of its list, and the list tells all of them
/// the answer standing now, with the note given beside it. What somebody said before is told by no
/// list: an answer replaces the one before it, words and all. Only whoever runs the trip or event —
/// the people who may edit its list — reads the earlier answers too, out of the history, and is
/// shown who has been taken off the list.
/// </remarks>
public static class TripInvitationDisclosure
{
    /// <summary>
    /// Names given for an invitation's change that is withheld whole. Always the same ones, because
    /// naming the fields that moved would say what kind of change it was.
    /// </summary>
    public static readonly IReadOnlyList<string> WithheldNames =
        [nameof(TripInvitation.CaverId), nameof(TripInvitation.Response), nameof(TripInvitation.Note)];

    /// <summary>
    /// Whether the list shows this row to a caller. An invitation that was withdrawn is shown to
    /// whoever may edit the list and to nobody else, the person it was about included.
    /// </summary>
    public static bool IsOnTheListFor(TripInvitation row, bool mayEditList)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.WithdrawnAt is null || mayEditList;
    }

    /// <summary>
    /// Whether a recorded value of one of the row's fields is what the list shows for it now. A
    /// field the list does not carry answers no, so one added later is withheld until it is decided.
    /// </summary>
    public static bool IsStated(TripInvitation row, string property, JsonNode? recorded)
    {
        ArgumentNullException.ThrowIfNull(row);
        return property switch
        {
            nameof(TripInvitation.CaverId) => SameId(recorded, row.CaverId),
            nameof(TripInvitation.TripLogId) => SameId(recorded, row.TripLogId),
            nameof(TripInvitation.EventId) => SameId(recorded, row.EventId),
            nameof(TripInvitation.InvitedByUserId) => SameId(recorded, row.InvitedByUserId),
            nameof(TripInvitation.RespondedByUserId) => SameId(recorded, row.RespondedByUserId),
            nameof(TripInvitation.Response) =>
                Text(recorded) == JsonNamingPolicy.CamelCase.ConvertName(row.Response.ToString()),
            nameof(TripInvitation.Note) => Text(recorded) == row.Note,
            nameof(TripInvitation.InvitedAt) => SameMoment(recorded, row.InvitedAt),
            nameof(TripInvitation.RespondedAt) => SameMoment(recorded, row.RespondedAt),
            nameof(TripInvitation.SelectedAt) => SameMoment(recorded, row.SelectedAt),
            _ => false,
        };
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool SameId(JsonNode? recorded, Guid? current) =>
        Guid.TryParse(Text(recorded), out var id) ? id == current : current is null && recorded is null;

    // The history keeps a moment as it was before the database rounded it to microseconds.
    private static bool SameMoment(JsonNode? recorded, DateTimeOffset? current) =>
        DateTimeOffset.TryParse(
            Text(recorded), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)
            ? current is { } now && (now - moment).Duration() < TimeSpan.FromMilliseconds(1)
            : current is null && recorded is null;
}
