// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Joins;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An invented Therion project of two small caves, and an invented survey to join to it. Names,
/// stations and coordinates are made up.
/// </summary>
internal static class JoinSurveys
{
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";

    public const string Config = "encoding utf-8\nsource caves/system.th\nexport model -o system.lox\n";

    public const string System = """
        encoding utf-8
        survey system -title "Invented system"
          input north.th
          input south.th
          centreline
            cs UTM34N
            fix 1@north 500000 5100000 800
          endcentreline
          equate 3@north 1@south
          map all-plan -projection plan
            north-plan@north
          endmap
        endsurvey

        """;

    public const string North = """
        encoding utf-8
        survey north
          centreline
            data normal from to length compass clino
            1 2 10.0 0 0
            2 3 8.5 90 -5
            3 4 6.0 45 2
          endcentreline
          input north.th2
          map north-plan -projection plan
            north-p1
          endmap
        endsurvey

        """;

    public const string South = """
        encoding utf-8
        survey south
          centreline
            data normal from to length compass clino
            1 2 7.0 180 0
          endcentreline
        endsurvey

        """;

    /// <summary>A drawing of a square room: Therion stops at a map of an empty one.</summary>
    public const string Drawing = "encoding utf-8\nscrap north-p1 -projection plan -scale [0 0 100 0 0 0 10 0 m]\n" + Room + "endscrap\n";

    private const string Room = "  line wall\n    0 0\n    100 0\n    100 60\n    0 60\n    0 0\n  endline\n";

    /// <summary>
    /// The survey to join, as TopoDroid writes one: its sketch and its map are comments, its position is
    /// live. The position is made up of digits that no time of day has, for the tests that look for it.
    /// </summary>
    public const string New = """
        encoding utf-8
        survey branch -title "Invented branch"
          centreline
            cs long-lat
            fix 0 24.713596 46.291847 500
            date 2026.10.25
            data normal from to length compass clino
            0 1 5.20 30.0 -10.0
            1 2 4.10 60.0 0.0
          endcentreline

          # input "branch-1p.th2"

          # map branch-plan -projection plan
          #   branch-1p
          # endmap
        endsurvey

        """;

    public const string NewDrawing = "encoding utf-8\nscrap branch-1p -projection plan -scale [0 0 100 0 0 0 10 0 m]\n" + Room + "endscrap\n";

    public static Dictionary<string, string> Project() => new(StringComparer.Ordinal)
    {
        ["thconfig"] = Config,
        ["caves/system.th"] = System,
        ["caves/north.th"] = North,
        ["caves/north.th2"] = Drawing,
        ["caves/south.th"] = South,
        ["README.md"] = "An invented project.\n",
    };

    public static JoinTree Tree(IReadOnlyDictionary<string, string> files) =>
        JoinTree.Of(files.ToDictionary(f => f.Key, f => Encoding.UTF8.GetBytes(f.Value), StringComparer.Ordinal));

    public static JoinUploadFiles Survey(string text = New, bool withDrawing = true) => new(
        "branch.th",
        Tree(withDrawing
            ? new Dictionary<string, string> { ["branch.th"] = text, ["branch-1p.th2"] = NewDrawing }
            : new Dictionary<string, string> { ["branch.th"] = text }));

    public static JoinStationRef Ours(string name) => new(JoinStationRef.New, name);

    public static JoinStationRef Theirs(string name) => new(JoinStationRef.Project, name);

    public static JoinTie Equate(params JoinStationRef[] stations) => new(JoinTie.Equate, stations);

    /// <summary>The survey's first station is the end of the northern cave.</summary>
    public static JoinRequest Request() => new(Ties: [Equate(Ours("0@branch"), Theirs("4@north.system"))]);

    /// <summary>A new, empty folder of the test's own.</summary>
    public static string Folder() => Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"join-{Guid.NewGuid():N}")).FullName;
}
