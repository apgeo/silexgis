// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>A survey of the project a new survey is put into: the file that opens it, and its full name.</summary>
/// <param name="File">The file, relative to the repository's root.</param>
/// <param name="Survey">The survey's full name, innermost first, as in <c>north.system</c>; empty for the file's own top level.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JoinPlace(string File, string Survey);

/// <summary>A station of one of the two surveys, by its full name.</summary>
/// <param name="Side"><c>new</c> or <c>project</c>.</param>
/// <param name="Name">Its name as Therion writes it, as in <c>12@north.system</c>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JoinStationRef(string Side, string Name)
{
    public const string New = "new";

    public const string Project = "project";
}

/// <summary>
/// One way the new survey is held in place: <c>equate</c>, two or more names of one point, given in
/// <paramref name="Stations"/>; or <c>fix</c>, one station of the new survey given a position,
/// with the members after it.
/// </summary>
/// <param name="Kind"><c>equate</c> or <c>fix</c>.</param>
/// <param name="Stations">For an equate, the stations that are one point.</param>
/// <param name="Station">For a fix, the station of the new survey.</param>
/// <param name="Cs">For a fix, the coordinate system, as Therion names it.</param>
/// <param name="X">For a fix, the first coordinate, as it is written into the file.</param>
/// <param name="Y">For a fix, the second coordinate, as it is written into the file.</param>
/// <param name="Z">For a fix, the height, as it is written into the file.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JoinTie(
    string Kind,
    IReadOnlyList<JoinStationRef>? Stations = null,
    JoinStationRef? Station = null,
    string? Cs = null,
    string? X = null,
    string? Y = null,
    string? Z = null)
{
    public const string Equate = "equate";

    public const string Fix = "fix";
}

/// <summary>A map of the new survey put into a map of the project.</summary>
/// <param name="Map">The new survey's map, by its full name.</param>
/// <param name="Into">The project's map that is to hold it, by its full name.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JoinMap(string Map, string Into);

/// <summary>
/// What somebody asks of a join: one document for the simple and the expert screen alike. A member
/// that is null is left to SilexGIS, whose choice the answer to a check names.
/// </summary>
/// <param name="Version">The document's form; 1.</param>
/// <param name="Place">Where the survey is read from; null for the survey that holds the project's station.</param>
/// <param name="Nest">Whether the survey goes inside the survey of the project's station, rather than beside it. Ignored with a place given.</param>
/// <param name="Folder">The folder of the repository its files are put into; null for the folder of the file it is read from.</param>
/// <param name="Ties">What holds it in place, one to twenty; none only when its own fixed points are kept.</param>
/// <param name="OwnFixes">What becomes of the survey's own fixed points: <c>comment</c>, <c>remove</c> or <c>keep</c>; null for <c>remove</c> when its cave is protected and <c>comment</c> otherwise.</param>
/// <param name="CoordinateSystem">The coordinate system its own fixed points are said to be in, in place of the one it names; only when they are kept.</param>
/// <param name="Declination">The declination written into the survey, in degrees; null to leave what it has.</param>
/// <param name="Sketches">Whether its drawings are copied along.</param>
/// <param name="Maps">Its maps put into maps of the project.</param>
/// <param name="Comment">A line written as a comment above what is added.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JoinRequest(
    int Version = JoinRequest.CurrentVersion,
    JoinPlace? Place = null,
    bool Nest = false,
    string? Folder = null,
    IReadOnlyList<JoinTie>? Ties = null,
    string? OwnFixes = null,
    string? CoordinateSystem = null,
    string? Declination = null,
    bool Sketches = true,
    IReadOnlyList<JoinMap>? Maps = null,
    string? Comment = null)
{
    public const int CurrentVersion = 1;

    /// <summary>The most bytes the document may take as JSON.</summary>
    public const int MaxBytes = 64 * 1024;

    public const string OwnFixesComment = "comment";

    public const string OwnFixesRemove = "remove";

    public const string OwnFixesKeep = "keep";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The request stored as <paramref name="json"/>; null for anything that is not one.</summary>
    public static JoinRequest? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<JoinRequest>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
