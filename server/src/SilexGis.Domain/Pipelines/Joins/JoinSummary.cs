// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>A build target of the project, whose Therion configuration says where the project begins.</summary>
public sealed record JoinBuildTarget(string Id, string Thconfig);

/// <summary>One map of a survey: its full name, its file, and what it draws.</summary>
/// <param name="Name">Its full name, as in <c>all-plan@system</c>.</param>
/// <param name="File">The file that holds it.</param>
/// <param name="Projection">The projection it is said to be in, or that its members are in; null when nothing says.</param>
/// <param name="HoldsScraps">Whether its members are drawings rather than other maps; a map holds one kind only.</param>
public sealed record JoinMapName(string Name, string File, string? Projection, bool HoldsScraps);

/// <summary>What the preparing read of the two surveys: names and counts, no coordinate.</summary>
/// <param name="NewStations">How many stations the new survey has.</param>
/// <param name="ProjectStations">How many stations the project has.</param>
/// <param name="Targets">The project's build targets, in the order of its definition.</param>
/// <param name="Target">The one whose configuration was read.</param>
/// <param name="Roots">The surveys at the project's top level, by name; the first twenty.</param>
/// <param name="RootCount">How many surveys are at its top level: exactly one is what the simple way needs.</param>
/// <param name="NewFile">The new survey's file name.</param>
/// <param name="NewSurvey">The name of the survey at its top level; null when it opens none.</param>
/// <param name="NewMaps">The new survey's maps, the first five hundred.</param>
/// <param name="ProjectMaps">The project's maps, the first five hundred.</param>
/// <param name="NewFixes">How many fixed points the new survey has of its own.</param>
/// <param name="NewSystems">The coordinate systems they are in.</param>
/// <param name="ProjectSystems">The coordinate systems the project's fixed points are in.</param>
/// <param name="CaveProtected">Whether the position of the new survey's cave is protected.</param>
/// <param name="UploadDeclination">The declination recorded with the upload, in degrees; a hint, never applied by itself.</param>
/// <param name="Sketches">How many drawings came with the survey.</param>
public sealed record JoinReading(
    int NewStations,
    int ProjectStations,
    IReadOnlyList<JoinBuildTarget> Targets,
    string? Target,
    IReadOnlyList<string> Roots,
    int RootCount,
    string NewFile,
    string? NewSurvey,
    IReadOnlyList<JoinMapName> NewMaps,
    IReadOnlyList<JoinMapName> ProjectMaps,
    int NewFixes,
    IReadOnlyList<string> NewSystems,
    IReadOnlyList<string> ProjectSystems,
    bool CaveProtected,
    double? UploadDeclination,
    int Sketches);

/// <summary>One thing a check found.</summary>
/// <param name="Code">Its code (<see cref="JoinCodes.Findings"/>).</param>
/// <param name="Level">How much it stands in the way.</param>
/// <param name="Field">The member of the request it belongs to, as in <c>ties[0]</c>; null when it is about none.</param>
/// <param name="File">The file it is about; null when it is about none.</param>
/// <param name="Name">The station, survey, map or letter it is about; null when it is about none.</param>
public sealed record JoinFinding(string Code, JoinFindingLevel Level, string? Field = null, string? File = null, string? Name = null);

/// <summary>What SilexGIS chose where the request left it to choose, and what it took where the request said.</summary>
/// <param name="Place">Where the new survey is read from.</param>
/// <param name="Folder">The folder its files are put into; empty for the repository's root.</param>
/// <param name="OwnFixes">What becomes of its own fixed points.</param>
/// <param name="TiePlaces">Where each tie is written, in the order of the request's ties.</param>
public sealed record JoinChoices(JoinPlace? Place, string? Folder, string OwnFixes, IReadOnlyList<JoinPlace?> TiePlaces);

/// <summary>One file the join changes or adds.</summary>
/// <param name="Path">Its path in the repository.</param>
/// <param name="New">Whether the repository does not have it yet.</param>
/// <param name="SizeBytes">Its size with the join in it.</param>
/// <param name="AddedLines">How many lines are added.</param>
/// <param name="RemovedLines">How many lines are taken out or replaced.</param>
public sealed record JoinFileChange(string Path, bool New, long SizeBytes, int AddedLines, int RemovedLines);

/// <summary>What checking one revision of a join's request came to.</summary>
/// <param name="Revision">The revision checked.</param>
/// <param name="Findings">What was found, those that stand in the way first.</param>
/// <param name="Choices">What was chosen; null when it did not get that far.</param>
/// <param name="Files">The files changed and added; empty when a finding stops the join.</param>
/// <param name="PositionInFiles">Whether SilexGIS found the position of a cave in what is added, or the cave is protected.</param>
public sealed record JoinCheck(
    int Revision, IReadOnlyList<JoinFinding> Findings, JoinChoices? Choices, IReadOnlyList<JoinFileChange> Files, bool PositionInFiles)
{
    /// <summary>Whether something found stands in the way of the join.</summary>
    [JsonIgnore]
    public bool Stopped => Findings.Any(f => f.Level == JoinFindingLevel.Stops);
}

/// <summary>A place the new survey can be read from.</summary>
/// <param name="File">The file the line goes into.</param>
/// <param name="Survey">The survey it goes into, by its full name; empty for the file's own top level.</param>
/// <param name="Reason">One of the reasons below.</param>
/// <param name="Chosen">Whether the last check took it.</param>
public sealed record JoinPlaceOffer(string File, string Survey, string Reason, bool Chosen)
{
    /// <summary>The survey holds ties already.</summary>
    public const string HoldsTies = "already-ties";

    /// <summary>A file with ties and no survey of its own.</summary>
    public const string FileOfTies = "file-of-ties";

    /// <summary>The survey of the project's station itself.</summary>
    public const string SurveyItself = "survey-itself";

    /// <summary>A survey around the station's.</summary>
    public const string Above = "above";
}

/// <summary>What is kept of a join's preparing and its last check.</summary>
/// <param name="Places">Where the survey could be read from, the nearest to the project's station first.</param>
/// <param name="CheckedProtected">Whether the place of the survey's cave was protected when the check was made.</param>
public sealed record JoinSummary(
    JoinReading? Reading = null, JoinCheck? Check = null, IReadOnlyList<JoinPlaceOffer>? Places = null, bool CheckedProtected = false)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The summary stored as <paramref name="json"/>; an empty one for nothing, or for anything that is not one.</summary>
    public static JoinSummary Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JoinSummary();
        }

        try
        {
            return JsonSerializer.Deserialize<JoinSummary>(json, Json) ?? new JoinSummary();
        }
        catch (JsonException)
        {
            return new JoinSummary();
        }
    }
}
