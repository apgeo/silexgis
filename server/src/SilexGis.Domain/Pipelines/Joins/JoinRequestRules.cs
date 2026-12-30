// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>One thing wrong with a request's form: the member it is about, and what is asked of it.</summary>
public sealed record JoinRequestProblem(string Field, string Message);

/// <summary>
/// The form a join's request has to have before anything is read for it.
/// </summary>
/// <remarks>
/// Every text of a request that reaches a Therion file is held to a form here: a line break in a
/// comment or in a coordinate system would be a line of Therion, which the compiler runs. Whether
/// the names it gives exist is not asked here but of the lists the preparing made.
/// </remarks>
public static partial class JoinRequestRules
{
    public const int MaxTies = 20;

    public const int MaxStationsOfATie = 10;

    public const int MaxMaps = 20;

    public const int MaxCommentLength = 200;

    public const int MaxNameLength = 300;

    public const int MaxFolderLength = 300;

    public const int MaxPathLength = 1024;

    /// <summary>What is wrong with <paramref name="request"/>; empty when its form is right.</summary>
    public static IReadOnlyList<JoinRequestProblem> Problems(JoinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var problems = new List<JoinRequestProblem>();
        void Add(string field, string message) => problems.Add(new JoinRequestProblem(field, message));

        if (request.Version != JoinRequest.CurrentVersion)
        {
            Add("version", string.Create(CultureInfo.InvariantCulture, $"Only version {JoinRequest.CurrentVersion} of a join's request is read."));
        }

        if (request.Place is { } place)
        {
            if (!IsRelativePath(place.File))
            {
                Add("place.file", "Give a file of the project.");
            }

            if (place.Survey is null || (place.Survey.Length > 0 && !IsName(place.Survey)))
            {
                Add("place.survey", "Give a survey of the project, or nothing for the file's top level.");
            }
        }

        if (request.Folder is { } folder && !IsFolder(folder))
        {
            Add("folder", "Give a folder inside the repository, without '..', hidden folders or characters a file name cannot have.");
        }

        // A survey whose own fixed points are kept is placed by them, and needs no tie to be placed.
        var ties = request.Ties;
        if (ties is null or { Count: 0 })
        {
            if (request.OwnFixes != JoinRequest.OwnFixesKeep)
            {
                Add("ties", $"Give from 1 to {MaxTies} ties.");
            }
        }
        else if (ties.Count > MaxTies)
        {
            Add("ties", $"Give from 1 to {MaxTies} ties.");
        }
        else
        {
            for (var i = 0; i < ties.Count; i++)
            {
                AddTieProblems(ties[i], string.Create(CultureInfo.InvariantCulture, $"ties[{i}]"), Add);
            }
        }

        if (request.OwnFixes is not (null or JoinRequest.OwnFixesComment or JoinRequest.OwnFixesRemove or JoinRequest.OwnFixesKeep))
        {
            Add("ownFixes", "Its own fixed points are turned into comments, removed or kept.");
        }

        if (request.CoordinateSystem is { } system)
        {
            if (!JoinCoordinateSystems.IsKnown(system))
            {
                Add("coordinateSystem", "Give a coordinate system Therion knows.");
            }
            else if (request.OwnFixes != JoinRequest.OwnFixesKeep)
            {
                Add("coordinateSystem", "A coordinate system is given only with the survey's own fixed points kept.");
            }
        }

        if (request.Declination is { } declination
            && (!IsNumber(declination) || Math.Abs(double.Parse(declination, CultureInfo.InvariantCulture)) > 180))
        {
            Add("declination", "Give the declination in degrees, between -180 and 180.");
        }

        if (request.Maps is { } maps)
        {
            if (maps.Count > MaxMaps)
            {
                Add("maps", $"Give at most {MaxMaps} maps.");
            }
            else
            {
                for (var i = 0; i < maps.Count; i++)
                {
                    if (maps[i] is null || !IsName(maps[i].Map) || !IsName(maps[i].Into))
                    {
                        Add(string.Create(CultureInfo.InvariantCulture, $"maps[{i}]"), "Name a map of the new survey and the map of the project it goes into.");
                    }
                }
            }
        }

        // With a backslash at its end the comment would take the line below it with it.
        if (request.Comment is { } comment
            && (comment.Length > MaxCommentLength || !IsOneLine(comment) || TherionStatements.GoesOn(comment)))
        {
            Add("comment", $"A comment is one line of at most {MaxCommentLength} characters that does not end in a backslash.");
        }

        if (problems.Count == 0 && Encoding.UTF8.GetByteCount(request.ToJson()) > JoinRequest.MaxBytes)
        {
            Add("request", "The request is too large.");
        }

        return problems;
    }

    private static void AddTieProblems(JoinTie? tie, string field, Action<string, string> add)
    {
        switch (tie?.Kind)
        {
            case JoinTie.Equate:
                if (tie.Stations is not { Count: >= 2 and <= MaxStationsOfATie } stations)
                {
                    add(field + ".stations", $"Give from 2 to {MaxStationsOfATie} stations that are one point.");
                    return;
                }

                if (stations.Any(s => s is null || s.Side is not (JoinStationRef.New or JoinStationRef.Project) || !IsName(s.Name)))
                {
                    add(field + ".stations", "Each station is one of the new survey or of the project, by its full name.");
                }
                else if (stations.All(s => s.Side == stations[0].Side))
                {
                    add(field + ".stations", "A tie names at least one station of the new survey and one of the project.");
                }
                else if (stations.Distinct().Count() != stations.Count)
                {
                    add(field + ".stations", "A station is named twice in one tie.");
                }

                if (tie.Station is not null || tie.Cs is not null || tie.X is not null || tie.Y is not null || tie.Z is not null)
                {
                    add(field, "A tie of stations carries no position.");
                }

                break;
            case JoinTie.Fix:
                if (tie.Station is not { Side: JoinStationRef.New } station || !IsName(station.Name))
                {
                    add(field + ".station", "Give the station of the new survey whose position is known.");
                }

                if (!JoinCoordinateSystems.IsKnown(tie.Cs))
                {
                    add(field + ".cs", "Give a coordinate system Therion knows.");
                }

                foreach (var (name, value) in new[] { ("x", tie.X), ("y", tie.Y), ("z", tie.Z) })
                {
                    if (!IsNumber(value))
                    {
                        add(field + "." + name, "Give a number of at most eight digits before the point and four after it.");
                    }
                }

                if (tie.Stations is not null)
                {
                    add(field, "A tie by a position names one station.");
                }

                break;
            default:
                add(field + ".kind", "A tie is 'equate' or 'fix'.");
                break;
        }
    }

    /// <summary>A number as it may be written into a file: digits, at most one point, no thousands sign, no exponent.</summary>
    public static bool IsNumber(string? text) => text is not null && Number().IsMatch(text);

    /// <summary>
    /// A station's, a survey's or a map's full name as a request may give it: no white space, no
    /// control character and none of the signs that end a word or begin a comment in Therion.
    /// </summary>
    public static bool IsName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || "\"#\\[]{}();,=".Contains(c, StringComparison.Ordinal));

    /// <summary>Whether a text is one line: no control character, no line or paragraph separator.</summary>
    public static bool IsOneLine(string text) => !text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085');

    /// <summary>A path of a file of the project as a request may name it; whether it is one is asked of the list of places.</summary>
    public static bool IsRelativePath(string? path) =>
        path is { Length: > 0 and <= MaxPathLength } && IsOneLine(path) && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal)
        && path.Split('/').All(p => p is not ("" or "." or ".."));

    /// <summary>A folder new files may be put into: a relative path of names every system can hold, none hidden. Empty is the repository's root.</summary>
    public static bool IsFolder(string? folder) =>
        folder is { Length: <= MaxFolderLength } && (folder.Length == 0 || folder.Split('/').All(IsNewName));

    /// <summary>
    /// Whether a new file or folder may have this name on every system a repository is checked out on:
    /// not hidden, no character Windows refuses, no trailing point or space, none of its reserved names —
    /// and none of the signs that would end a word or a string in the line that reads it.
    /// </summary>
    public static bool IsNewName(string? name) =>
        name is { Length: > 0 and <= 200 }
        && name[0] is not ('.' or ' ' or '-')
        && name[^1] is not ('.' or ' ')
        && !name.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' || "\\/:*?\"<>|#".Contains(c, StringComparison.Ordinal))
        && !ReservedName().IsMatch(name);

    [GeneratedRegex(@"^-?\d{1,8}(\.\d{1,4})?\z", RegexOptions.CultureInvariant | RegexOptions.ECMAScript)]
    private static partial Regex Number();

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\..*)?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();
}
