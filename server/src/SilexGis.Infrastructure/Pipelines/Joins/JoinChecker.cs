// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using Therion.Semantics;
using Therion.Semantics.Linking;
using Therion.Syntax;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using Therion.Workspace.Linking;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>What a check is given: what is asked for, and the two sides' files.</summary>
/// <param name="Entry">The project's Therion configuration.</param>
/// <param name="Root">An existing folder of the caller's own with nothing in it.</param>
public sealed record JoinCheckInput(
    int Revision, JoinRequest Request, JoinUploadFiles Survey, JoinTree Project, string Entry, string Root, bool CaveProtected);

/// <summary>A file as the join leaves it.</summary>
/// <param name="Path">Its path in the repository.</param>
/// <param name="Before">Its bytes in the commit; null for a file the commit does not have.</param>
/// <param name="After">Its bytes with the join in it.</param>
public sealed record JoinChangedFile(string Path, byte[]? Before, byte[] After);

/// <summary>What came of a check.</summary>
/// <param name="Files">The changed files; empty when something found stands in the way.</param>
public sealed record JoinCheckResult(JoinCheck Check, IReadOnlyList<JoinPlaceOffer> Places, IReadOnlyList<JoinChangedFile> Files);

/// <summary>
/// Works out the lines that join a survey to a project, puts them into copies of the files, and reads
/// the result again to see that it says what was asked.
/// </summary>
/// <remarks>
/// <para>
/// Every name is worked out from the outline of the two sides, which follows <c>input</c> and
/// <c>-namespace</c> as the compiler does; the planner of the library, which writes the lines, is
/// given names relative to the file it writes into, so that nothing is asked of its own idea of where
/// a file stands. All changes are made to the commit's own text in one go.
/// </para>
/// <para>
/// The proof is the second reading: a tie counts only when the station names it was asked for, by
/// their exact full names, are in the joined project, tied. The library's own look-up of a reference
/// goes by the last part of a name and would find a station of another survey.
/// </para>
/// <para>
/// It touches no file but those it is given, and says nothing of what is in them beyond names.
/// </para>
/// </remarks>
public sealed class JoinChecker
{
    /// <summary>The most that is changed in one join.</summary>
    public const long MaxChangedBytes = 64L * 1024 * 1024;

    public const int MaxChangedFiles = 500;

    private const int MaxPlaces = 100;

    private readonly JoinCheckInput input;
    private readonly JoinRequest request;
    private readonly JoinLimits limits;
    private readonly CancellationToken ct;
    private readonly string projectRoot;
    private readonly string surveyRoot;
    private readonly string ownFixes;
    private readonly List<JoinFinding> findings = [];
    private readonly Dictionary<string, List<TextEdit>> edits = new(StringComparer.Ordinal);
    private readonly List<(Tie Tie, string? File)> written = [];

    private JoinChecker(JoinCheckInput input, JoinLimits limits, CancellationToken ct)
    {
        this.input = input;
        this.limits = limits;
        this.ct = ct;
        request = input.Request;
        projectRoot = Path.Combine(input.Root, "project");
        surveyRoot = Path.Combine(input.Root, "survey");
        ownFixes = request.OwnFixes ?? (input.CaveProtected ? JoinRequest.OwnFixesRemove : JoinRequest.OwnFixesComment);
    }

    /// <summary>A place lines are written at.</summary>
    /// <param name="Local">The surveys around it in its file, from the file's own top; empty for the top.</param>
    /// <param name="Scope">Its full scope, outermost name first.</param>
    private sealed record Spot(string File, ImmutableArray<string> Local, ImmutableArray<string> Scope)
    {
        public JoinPlace Place => new(File, JoinNames.Survey(Scope));

        public bool Same(Spot other) => File == other.File && Local.SequenceEqual(other.Local);
    }

    /// <summary>The changed files, with what the joined project is held to; nothing of the trees both sides were read into.</summary>
    /// <param name="Copied">Where the survey's own file is in the project.</param>
    /// <param name="Brought">Whether the join puts it there.</param>
    /// <param name="Hidden">Whether what it puts there says where something is, in a way no reader of commands sees.</param>
    /// <param name="Before">The project's shots, ties and fixed points without the join.</param>
    /// <param name="Stations">Its stations without the join.</param>
    /// <param name="Added">How many stations the survey has.</param>
    private sealed record Made(
        IReadOnlyList<JoinChangedFile> Changed, string Copied, bool Brought, bool Hidden, SurveySnapshot Before,
        IReadOnlyDictionary<string, JoinStation> Stations, int Added);

    /// <summary>One tie with its stations' names in the joined project.</summary>
    private sealed record Tie(string Field, ImmutableArray<string> Stations, JoinTie Asked);

    /// <exception cref="JoinRefusal">A side cannot be read within its limits.</exception>
    public static JoinCheckResult Check(JoinCheckInput input, JoinLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(limits);
        return new JoinChecker(input, limits, ct).Run();
    }

    private JoinCheckResult Run()
    {
        JoinWords.Check([(input.Project, input.Entry), (input.Survey.Tree, input.Survey.Entry)], input.Root, limits, ct);
        IReadOnlyList<JoinPlaceOffer> places = [];
        JoinChoices? choices = null;
        IReadOnlyList<JoinChangedFile> changed = [];
        var position = input.CaveProtected;
        try
        {
            if (Plan(ref places, ref choices) is { } made)
            {
                changed = made.Changed;
                CheckSize(changed);
                if (!findings.Any(f => f.Level == JoinFindingLevel.Stops))
                {
                    Verify(made, out var reveals);
                    position |= reveals || made.Hidden;
                }
            }
        }
        catch (JoinStopped stopped)
        {
            findings.Add(stopped.Finding);
        }

        if (position)
        {
            Find(JoinCodes.PositionInFiles);
        }

        var check = new JoinCheck(
            input.Revision,
            [.. findings.Distinct().OrderByDescending(f => f.Level).Take(200)],
            choices,
            [],
            position);
        return check.Stopped
            ? new JoinCheckResult(check, places, [])
            : new JoinCheckResult(check with { Files = [.. changed.Select(Describe)] }, places, changed);
    }

    /// <summary>
    /// Reads the two sides and makes the changed files; null when something found stands in the way.
    /// </summary>
    /// <remarks>
    /// A method that is not to be made a part of its caller: what the readers hold of the two sides is
    /// most of the memory of a check, and it has to be let go of before the joined project is read,
    /// which takes as much again.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Made? Plan(ref IReadOnlyList<JoinPlaceOffer> places, ref JoinChoices? choices)
    {
        var project = JoinSide.Read(input.Project, input.Entry, projectRoot, limits, ct);
        var raw = input.Survey.Tree.Read(input.Survey.Entry)!;
        var drawn = JoinCopy.Drawn(input.Survey, surveyRoot, limits);
        var added = JoinSide.Read(drawn.Tree, drawn.Entry, surveyRoot, limits, ct);
        CheckStations(project, added);

        var station = Equates().SelectMany(t => t.Asked.Stations!)
            .FirstOrDefault(s => s.Side == JoinStationRef.Project && project.Stations.ContainsKey(s.Name))?.Name;
        var place = PlaceOf(project, station);
        places = Offers(project, station, place);
        if (request.Place is null && project.Roots.Count != 1)
        {
            Find(project.Roots.Count == 0 ? JoinCodes.NoRoot : JoinCodes.SeveralRoots);
        }

        return place is null ? null : Join(project, added, drawn, raw, place, ref choices);
    }

    private Made? Join(
        JoinSide project, JoinSide added, JoinUploadFiles drawn, byte[] raw, Spot place, ref JoinChoices? choices)
    {
        var survey = added.Scan.Sources[added.Scan.Entry];
        var missing = JoinCopy.MissingSketches(added.Scan);
        foreach (var name in missing)
        {
            Find(JoinCodes.SketchMissing, file: name);
        }

        var text = JoinCopy.Edited(survey, new JoinCopyOptions(ownFixes, request.CoordinateSystem, request.Declination, request.Sketches, missing));
        var copy = text == survey.Text.Text ? drawn.Tree.Read(drawn.Entry)! : JoinCopy.Encode(survey.Text, drawn.Entry, text);
        if (JoinCopy.OutsideReference(added.Scan, text, request.Sketches, missing) is { } outside)
        {
            findings.Add(outside);
        }

        // The project may have the survey already: then only what ties it is left to add.
        var known = Holding(project, raw, copy);
        var reader = known is null ? null : project.Outline.Inputs.FirstOrDefault(i => i.Target == known);
        if (reader is not null)
        {
            place = new Spot(reader.File, reader.Local, reader.Scope);
            Find(JoinCodes.InputExists, file: known);
            if (project.Outline.Scopes[known!].Count > 1)
            {
                Find(JoinCodes.ReadTwice, file: known);
            }
        }

        if (project.Outline.Scopes[place.File].Count > 1)
        {
            Find(JoinCodes.ReadTwice, field: request.Place is null ? null : "place", file: place.File);
        }

        if (reader is null && TherionCompileCopy.SwallowedLines(text).Count > 0)
        {
            Find(JoinCodes.FileBroken, file: drawn.Entry);
        }

        var context = Context(project, drawn, copy, raw);
        var folder = request.Folder ?? DefaultFolder(context, place);
        choices = new JoinChoices(place.Place, folder, ownFixes, []);
        if (findings.Any(f => f.Level == JoinFindingLevel.Stops))
        {
            return null;
        }

        var copies = new List<FileCopy>();
        if (reader is null)
        {
            CheckNames(project, added, place);
            copies.AddRange(PlanInput(project, added, drawn, context, place, folder));
        }

        var ties = Ties(project.Outline, place.Scope);
        var spots = ties.Select(t => t.Asked.Kind == JoinTie.Equate ? PlanEquate(project, added, context, t, place, reader is not null) : PlanFix(project, t, place, reader)).ToList();
        choices = choices with { TiePlaces = [.. spots.Select(s => s?.Place)] };
        PlanMaps(project, added, place);
        if (findings.Any(f => f.Level == JoinFindingLevel.Stops))
        {
            return null;
        }

        if (edits.Count == 0 && copies.Count == 0)
        {
            Find(JoinCodes.AlreadyJoined, file: known);
            return null;
        }

        var changed = Apply(project, context, drawn, copy, copies);
        var hidden = reader is null && JoinCopy.HoldsHiddenPosition(survey, text, ownFixes);
        return new Made(changed, known ?? InFolder(folder, drawn.Entry), reader is null, hidden, project.Snapshot, project.Stations, added.Stations.Count);
    }

    // ---- What is asked of -------------------------------------------------------------------------

    private IEnumerable<Tie> Equates() => Ties(null, []).Where(t => t.Asked.Kind == JoinTie.Equate);

    /// <summary>The ties with their stations' names once the survey is read in <paramref name="scope"/> of a project; their own names while there is none.</summary>
    private List<Tie> Ties(JoinOutline? project, ImmutableArray<string> scope)
    {
        var asked = request.Ties ?? [];
        string There(JoinStationRef station) => project?.Resolve(station.Name, scope) ?? station.Name;
        return [.. asked.Select((tie, i) => new Tie(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ties[{i}]"),
            tie.Kind == JoinTie.Equate
                ? [.. tie.Stations!.Select(s => s.Side == JoinStationRef.New ? There(s) : s.Name)]
                : [There(tie.Station!)],
            tie))];
    }

    private void CheckStations(JoinSide project, JoinSide added)
    {
        foreach (var tie in Ties(null, []))
        {
            foreach (var station in tie.Asked.Stations ?? [tie.Asked.Station!])
            {
                var side = station.Side == JoinStationRef.New ? added : project;
                if (!side.Stations.TryGetValue(station.Name, out var known))
                {
                    Find(JoinCodes.StationUnknown, tie.Field, name: station.Name);
                }
                else if (side.Outline.Scopes.TryGetValue(known.File, out var scopes) && scopes.Count > 1)
                {
                    Find(JoinCodes.ReadTwice, tie.Field, known.File);
                }
            }
        }
    }

    /// <summary>
    /// Where the survey is read from: the place given; beside or inside the survey of the project's
    /// first station; or, with no such station, the project's one main survey.
    /// </summary>
    private Spot? PlaceOf(JoinSide project, string? station)
    {
        if (request.Place is { } asked)
        {
            var given = asked.Survey.Length == 0
                ? !JoinScan.IsConfiguration(asked.File) && project.Outline.Scopes.TryGetValue(asked.File, out var scopes) ? new Spot(asked.File, [], scopes[0]) : null
                : project.Outline.Surveys.FirstOrDefault(s => s.File == asked.File && s.Name == asked.Survey) is { } survey ? SpotOf(survey) : null;
            if (given is null)
            {
                Find(JoinCodes.PlaceGone, "place", asked.File, asked.Survey);
            }

            return given;
        }

        ImmutableArray<string> scope;
        if (station is not null)
        {
            scope = SurveyLinkPlanner.DefaultScope(new QualifiedName([.. JoinNames.ScopeOf(station), JoinNames.PointOf(station)]), request.Nest);
        }
        else if (project.Roots.Count == 1 && !Equates().Any())
        {
            scope = [project.Roots[0]];
        }
        else
        {
            if (!Equates().Any())
            {
                Find(JoinCodes.RequestIncomplete, "place");
            }

            return null;
        }

        var spot = SpotsAt(project, scope).OrderBy(s => s.Reason == JoinPlaceOffer.FileOfTies).Select(s => s.Spot).FirstOrDefault();
        if (spot is null)
        {
            // The survey is written in the project's configuration itself, where nothing can be put into it.
            Find(JoinCodes.PlaceOutside, "place", name: JoinNames.Survey(scope));
        }

        return spot;
    }

    private static Spot SpotOf(OutlinedSurvey survey) => new(survey.File, survey.Local, survey.Path);

    /// <summary>The places whose lines stand in exactly the survey of <paramref name="scope"/>, those that hold ties already first.</summary>
    private static List<(Spot Spot, string? Reason)> SpotsAt(JoinSide project, ImmutableArray<string> scope)
    {
        var tied = project.Outline.Equates.Where(e => e.Scope.SequenceEqual(scope)).Select(e => e.File).ToHashSet(StringComparer.Ordinal);
        var surveys = project.Outline.Surveys.Where(s => s.Path.SequenceEqual(scope)).ToList();
        var files = project.Outline.Scopes
            .Where(f => !JoinScan.IsConfiguration(f.Key) && f.Value[0].SequenceEqual(scope))
            .Select(f => (Spot: new Spot(f.Key, [], scope), HasTies: tied.Contains(f.Key) && !surveys.Any(s => s.File == f.Key)))
            .Where(f => f.HasTies || scope.IsEmpty)
            .OrderBy(f => f.Spot.File, StringComparer.Ordinal)
            .ToList();
        return
        [
            .. surveys.Where(s => HoldsTies(s.Block)).Select(s => (SpotOf(s), (string?)JoinPlaceOffer.HoldsTies)),
            .. files.Where(f => f.HasTies).Select(f => (f.Spot, (string?)JoinPlaceOffer.FileOfTies)),
            .. surveys.Where(s => !HoldsTies(s.Block)).Select(s => (SpotOf(s), (string?)null)),
            .. files.Where(f => !f.HasTies).Select(f => (f.Spot, (string?)null)),
        ];

        static bool HoldsTies(SurveyCommand survey) => survey.Children.Any(c => c is EquateCommand);
    }

    /// <summary>The places the survey could be read from, from the station's own survey outwards.</summary>
    private static List<JoinPlaceOffer> Offers(JoinSide project, string? station, Spot? chosen)
    {
        var offers = new List<JoinPlaceOffer>();
        var scope = station is not null ? JoinNames.ScopeOf(station) : chosen?.Scope ?? [];
        for (var level = scope.Length; level >= 0 && offers.Count < MaxPlaces; level--)
        {
            foreach (var (spot, reason) in SpotsAt(project, scope[..level]))
            {
                offers.Add(new JoinPlaceOffer(
                    spot.File,
                    spot.Place.Survey,
                    reason ?? (level == scope.Length ? JoinPlaceOffer.SurveyItself : JoinPlaceOffer.Above),
                    chosen is not null && spot.Same(chosen)));
            }
        }

        if (chosen is not null && !offers.Any(o => o.Chosen))
        {
            offers.Insert(0, new JoinPlaceOffer(chosen.File, chosen.Place.Survey, JoinPlaceOffer.Above, Chosen: true));
        }

        return [.. offers.Take(MaxPlaces)];
    }

    // ---- What is there already --------------------------------------------------------------------

    /// <summary>The project's file with the survey as it was sent or as it would be put in; null when it has none.</summary>
    private static string? Holding(JoinSide project, byte[] raw, byte[] copy)
    {
        var digests = new[] { raw, copy }.Select(SourceFileIo.Digest).ToHashSet(StringComparer.Ordinal);
        return project.Scan.Sources.Values.FirstOrDefault(s => digests.Contains(s.Text.Sha256))?.Path;
    }

    /// <summary>A survey of the same name at the place, or, for a survey file that opens none, a station of the same name.</summary>
    private void CheckNames(JoinSide project, JoinSide added, Spot place)
    {
        var names = project.Outline.Surveys.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var survey in added.Outline.Surveys.Where(s => s.Path.Length == 1))
        {
            if (names.Contains(JoinNames.Survey(place.Scope.AddRange(survey.Path))))
            {
                Find(JoinCodes.SurveyNameTaken, file: place.File, name: survey.Path[0]);
            }
        }

        foreach (var station in added.Stations.Keys.Where(s => !s.Contains('@', StringComparison.Ordinal)))
        {
            if (project.Stations.ContainsKey(project.Outline.NameOf(station, place.Scope)))
            {
                Find(JoinCodes.SurveyNameTaken, file: place.File, name: station);
                break;
            }
        }
    }

    // ---- What is written --------------------------------------------------------------------------

    /// <summary>What the library's planner is told of the project: texts by their path, and which files there are; no model of it.</summary>
    private LinkContext Context(JoinSide project, JoinUploadFiles drawn, byte[] copy, byte[] raw)
    {
        var empty = WorkspaceSemanticModel.Build(
            new Dictionary<string, ParseResult<TherionFile>>(), [], static _ => false, StringComparer.Ordinal);
        JoinSource? Source(string full) => JoinScan.RelativeOf(projectRoot, full) is { } path ? project.Scan.Sources.GetValueOrDefault(path) : null;
        return new LinkContext(
            empty,
            SurveyScopeResolver.Build(empty, static _ => null),
            full => Source(full)?.Text.Text,
            full => Source(full)?.Ast,
            full => JoinScan.RelativeOf(projectRoot, full) is { } path && input.Project.Has(path),
            (source, target) =>
            {
                var name = JoinScan.RelativeOf(surveyRoot, source);
                var there = JoinScan.RelativeOf(projectRoot, target) is { } path ? input.Project.Read(path) : null;
                return there is not null && name is not null
                    && (name == drawn.Entry ? there.AsSpan().SequenceEqual(copy) || there.AsSpan().SequenceEqual(raw) : there.AsSpan().SequenceEqual(drawn.Tree.Read(name)));
            });
    }

    /// <summary>The folder most of the files read at the place are in; empty for the repository's root.</summary>
    private string DefaultFolder(LinkContext context, Spot place)
    {
        var folder = SurveyLinkPlanner.DefaultTargetDirectory(context, Destination(place));
        return folder == projectRoot ? string.Empty
            : JoinScan.RelativeOf(projectRoot, folder) is { } inside ? inside
            : Path.GetDirectoryName(place.File)!.Replace(Path.DirectorySeparatorChar, '/');
    }

    private LinkDestination Destination(Spot spot) => new(JoinScan.FullOf(projectRoot, spot.File), spot.Local);

    private static string InFolder(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    private IReadOnlyList<FileCopy> PlanInput(JoinSide project, JoinSide added, JoinUploadFiles drawn, LinkContext context, Spot place, string folder)
    {
        var sketches = request.Sketches ? added.Scan.Drawings : [];
        CheckNewPaths(folder, [drawn.Entry, .. sketches]);
        if (findings.Any(f => f.Level == JoinFindingLevel.Stops))
        {
            return [];
        }

        var source = new SourceSurvey(JoinScan.FullOf(surveyRoot, drawn.Entry), added.Scan.Sources[drawn.Entry].Ast, SemanticModel.Empty);
        var plan = SurveyLinkPlanner.Plan(context, new LinkRequest(
            source,
            [],
            Destination(place),
            new LinkCopy(CopySource: true, folder.Length == 0 ? projectRoot : JoinScan.FullOf(projectRoot, folder), [.. sketches.Select(s => JoinScan.FullOf(surveyRoot, s))]),
            new LinkOptions(InsertInput: true, InsertEquate: false, request.Comment)));
        foreach (var warning in plan.Warnings)
        {
            switch (warning.Code)
            {
                case LinkWarningCode.TargetExists:
                    Find(JoinCodes.FileExists, "folder", InFolder(folder, drawn.Entry));
                    break;
                case LinkWarningCode.SketchExists:
                    Find(JoinCodes.SketchExists, "folder", warning.Subject is { } full ? JoinScan.RelativeOf(projectRoot, full) : null);
                    break;
                default:
                    FindOf(warning.Code, "place", place);
                    break;
            }
        }

        Keep(plan);
        return plan.Batch.Copies;
    }

    /// <summary>
    /// The names of new files and folders: such as every system a repository is checked out on can
    /// hold, and none that differs from one already there only in its capitals.
    /// </summary>
    private void CheckNewPaths(string folder, IReadOnlyList<string> names)
    {
        var there = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in input.Project.Paths)
        {
            for (var at = path.Length; at > 0; at = path.LastIndexOf('/', at - 1))
            {
                if (!there.TryAdd(path[..at], path[..at]) && at < path.Length)
                {
                    break;
                }
            }
        }

        var parts = folder.Length == 0 ? [] : folder.Split('/');
        for (var i = 1; i <= parts.Length; i++)
        {
            Check(string.Join('/', parts[..i]), parts[i - 1], isFolder: true);
        }

        foreach (var name in names)
        {
            Check(InFolder(folder, name), name, isFolder: false);
        }

        void Check(string path, string name, bool isFolder)
        {
            var exists = there.TryGetValue(path, out var known);
            var clash = exists && known != path && !(isFolder ? input.Project.Paths.Any(p => p.StartsWith(path + "/", StringComparison.Ordinal)) : input.Project.Has(path));
            if (clash || (!exists && !JoinRequestRules.IsNewName(name)) || (isFolder && input.Project.Has(path)))
            {
                Find(JoinCodes.FileNameRefused, isFolder ? "folder" : null, path);
            }
        }
    }

    /// <summary>Writes one tie into the nearest survey around all its stations; answers where, or null when it is written already or cannot be.</summary>
    private Spot? PlanEquate(JoinSide project, JoinSide added, LinkContext context, Tie tie, Spot place, bool alreadyRead)
    {
        if (project.Snapshot.Equates.Any(e => tie.Stations.All(e.Stations.Contains))
            || added.Snapshot.Equates.Any(e => tie.Stations.All(s => e.Stations.Any(n => project.Outline.Resolve(n, place.Scope) == s)))
            || written.Any(w => w.Tie.Asked.Kind == JoinTie.Equate && w.Tie.Stations.ToHashSet(StringComparer.Ordinal).SetEquals(tie.Stations)))
        {
            Find(JoinCodes.TieExists, tie.Field);
            return null;
        }

        var around = tie.Stations.Select(JoinNames.ScopeOf).Aggregate(Common);
        Spot? spot = null;
        for (var level = around.Length; level >= 0 && spot is null; level--)
        {
            var spots = SpotsAt(project, around[..level]);
            spot = spots.Where(s => s.Reason is not null).Concat(spots.Where(s => s.Spot.Same(place))).Concat(spots)
                .Select(s => s.Spot).FirstOrDefault();
        }

        if (spot is null)
        {
            Find(JoinCodes.PlaceOutside, tie.Field);
            return null;
        }

        if (project.Outline.Scopes[spot.File].Count > 1)
        {
            Find(JoinCodes.ReadTwice, tie.Field, spot.File);
            return null;
        }

        // Named from the file's own top: the surveys around the place in its file, then what is below it.
        var full = JoinScan.FullOf(projectRoot, spot.File);
        var members = tie.Stations.Select(s => new LinkMember(
            LinkSide.Workspace,
            full,
            new QualifiedName([.. spot.Local, .. JoinNames.ScopeOf(s)[spot.Scope.Length..], JoinNames.PointOf(s)]))).ToList();
        var said = !alreadyRead && spot.Same(place) ? null : request.Comment;
        var plan = SurveyLinkPlanner.Plan(context, new LinkRequest(
            new SourceSurvey(full, project.Scan.Sources[spot.File].Ast, SemanticModel.Empty),
            members,
            Destination(spot),
            LinkCopy.InPlace,
            new LinkOptions(InsertInput: false, InsertEquate: true, said)));
        foreach (var warning in plan.Warnings)
        {
            FindOf(warning.Code, tie.Field, spot);
        }

        Keep(plan);
        written.Add((tie, spot.File));
        return spot;
    }

    /// <summary>Writes a position for a station of the survey beside the line that reads it in.</summary>
    private Spot? PlanFix(JoinSide project, Tie tie, Spot place, OutlinedInput? reader)
    {
        var station = tie.Stations[0];
        var asked = tie.Asked;
        if (project.Snapshot.Fixes.Any(f => f.Station == station && f.Cs == asked.Cs && f.Values.Take(3).SequenceEqual([asked.X!, asked.Y!, asked.Z!])))
        {
            Find(JoinCodes.TieExists, tie.Field);
            return null;
        }

        var lines = new JoinLines(project.Scan.Sources[place.File].Text.Text);
        var name = JoinNames.From(station, place.Scope)!;
        string[] block = ["centreline", "  cs " + asked.Cs, $"  fix {name} {asked.X} {asked.Y} {asked.Z}", "endcentreline"];
        if (reader is not null)
        {
            var indent = lines.IndentAt(reader.Command.Span.StartOffset);
            Add(place.File, lines.InsertedAfter(reader.Command.Span.StartOffset, string.Join(lines.NewLine + indent, block)));
        }
        else if (edits.TryGetValue(place.File, out var planned) && planned.Count > 0)
        {
            // Under the line just written, at the same point of the file and as far in.
            var line = planned[0].NewText;
            var body = line.TrimStart('\r', '\n');
            var indent = body[..^body.TrimStart(' ', '\t').Length];
            Add(place.File, TextEdit.Insert(planned[0].Start, string.Concat(block.Select(l => indent + l + lines.NewLine))));
        }

        written.Add((tie, place.File));
        return place;
    }

    private void PlanMaps(JoinSide project, JoinSide added, Spot place)
    {
        if (request.Maps is not { Count: > 0 } asked)
        {
            return;
        }

        var theirs = new JoinMaps(project);
        var ours = new JoinMaps(added);
        for (var i = 0; i < asked.Count; i++)
        {
            var field = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"maps[{i}]");
            var into = theirs.Find(asked[i].Into);
            if (into is null || ours.Find(asked[i].Map) is null || !request.Sketches)
            {
                Find(JoinCodes.MapUnknown, field, name: into is null ? asked[i].Into : asked[i].Map);
                continue;
            }

            // First, whatever place was chosen: it names the way out, a map that can take this one.
            if (theirs.HoldsDrawings(into))
            {
                Find(JoinCodes.MapMixed, field, into.File, theirs.Above(asked[i].Into));
                continue;
            }

            var joined = project.Outline.Resolve(asked[i].Map, place.Scope);
            if (JoinNames.From(joined, into.Scope) is not { } member)
            {
                Find(JoinCodes.PlaceOutside, field, into.File, asked[i].Into);
                continue;
            }

            if (theirs.Find(joined) is not null && theirs.Reaches(asked[i].Into, joined))
            {
                Find(JoinCodes.MapExists, field, into.File, asked[i].Into);
                continue;
            }

            if (theirs.Reaches(joined, asked[i].Into))
            {
                Find(JoinCodes.MapCircle, field, into.File, asked[i].Into);
                continue;
            }

            if (theirs.ProjectionOf(asked[i].Into) is { } one && ours.ProjectionOf(asked[i].Map) is { } other && one != other)
            {
                Find(JoinCodes.MapProjection, field, into.File, asked[i].Into);
                continue;
            }

            if (project.Outline.Scopes[into.File].Count > 1)
            {
                Find(JoinCodes.ReadTwice, field, into.File);
                continue;
            }

            // The library looks for the first map of that name in what it is given: from this one's line on, that is this one.
            var text = project.Scan.Sources[into.File].Text.Text;
            var from = into.Block.Span.StartOffset == 0 ? 0 : text.LastIndexOf('\n', into.Block.Span.StartOffset - 1) + 1;
            var plan = MapMemberEdits.Plan(JoinScan.FullOf(projectRoot, into.File), text[from..], into.Block.Id, [member]);
            if (plan.Problem != MapEditProblem.None)
            {
                Find(JoinCodes.FileBroken, field, into.File);
                continue;
            }

            if (plan.Edit is { } edit)
            {
                Add(into.File, edit with { Start = edit.Start + from });
            }
        }
    }

    private void Keep(LinkPlan plan)
    {
        foreach (var group in plan.Batch.Edits)
        {
            foreach (var edit in group.Edits)
            {
                Add(JoinScan.RelativeOf(projectRoot, group.FilePath)!, edit);
            }
        }
    }

    private void Add(string path, TextEdit edit)
    {
        if (!edits.TryGetValue(path, out var list))
        {
            edits[path] = list = [];
        }

        if (!list.Contains(edit))
        {
            list.Add(edit);
        }
    }

    // ---- The result -------------------------------------------------------------------------------

    private List<JoinChangedFile> Apply(JoinSide project, LinkContext context, JoinUploadFiles drawn, byte[] copy, List<FileCopy> copies)
    {
        var batch = new EditBatch([.. edits.Select(e => new FileTextEdits(JoinScan.FullOf(projectRoot, e.Key), e.Value))], [], copies);
        bool Ours(string full) => JoinScan.RelativeOf(surveyRoot, full) is { } name && drawn.Tree.Has(name);
        var check = EditBatchChecker.Check(batch, context.ReadText, full => context.FileExists(full) || Ours(full), full => context.FileExists(full) || Ours(full));
        if (!check.Ok)
        {
            throw new JoinRefusal(JoinCodes.Unexpected);
        }

        var changed = new List<JoinChangedFile>();
        foreach (var (full, text) in check.NewTexts)
        {
            var path = JoinScan.RelativeOf(projectRoot, full)!;

            // Below a comment that ends in a backslash a line is written and never read.
            if (TherionCompileCopy.SwallowedLines(text).Except(TherionCompileCopy.SwallowedLines(project.Scan.Sources[path].Text.Text), StringComparer.Ordinal).Any())
            {
                Find(JoinCodes.FileBroken, file: path);
            }

            changed.Add(new JoinChangedFile(path, input.Project.Read(path), JoinCopy.Encode(project.Scan.Sources[path].Text, path, text)));
        }

        foreach (var file in copies)
        {
            var name = JoinScan.RelativeOf(surveyRoot, file.SourcePath)!;
            changed.Add(new JoinChangedFile(
                JoinScan.RelativeOf(projectRoot, file.DestinationPath)!, null, name == drawn.Entry ? copy : drawn.Tree.Read(name)!));
        }

        return [.. changed.OrderBy(c => c.Path, StringComparer.Ordinal)];
    }

    private void CheckSize(IReadOnlyList<JoinChangedFile> changed)
    {
        if (changed.Count > MaxChangedFiles || changed.Sum(c => (long)c.After.Length) > MaxChangedBytes)
        {
            Find(JoinCodes.ChangesTooLarge);
        }
    }

    /// <summary>Reads the joined project and holds it to what was asked.</summary>
    private void Verify(Made made, out bool reveals)
    {
        var (changed, copied, brought, _, before, stations, added) = made;
        reveals = false;
        JoinSide joined;
        try
        {
            joined = JoinSide.Read(input.Project.With(changed.ToDictionary(c => c.Path, c => c.After, StringComparer.Ordinal)), input.Entry, projectRoot, WithTheJoin(), ct);
        }
        catch (JoinRefusal refusal) when (JoinCodes.Findings.ContainsKey(refusal.Code))
        {
            Find(refusal.Code, file: refusal.File);
            return;
        }

        foreach (var (tie, file) in written)
        {
            var held = tie.Asked.Kind == JoinTie.Equate
                ? joined.Snapshot.Equates.Any(e => e.File == file && e.Stations.ToHashSet(StringComparer.Ordinal).SetEquals(tie.Stations))
                : joined.Snapshot.Fixes.Any(f => f.File == file && f.Station == tie.Stations[0] && f.Cs == tie.Asked.Cs
                    && f.Values.Take(3).SequenceEqual([tie.Asked.X!, tie.Asked.Y!, tie.Asked.Z!]));
            if (!held || !tie.Stations.All(joined.Stations.ContainsKey))
            {
                Find(JoinCodes.TieNotResolved, tie.Field, file);
            }
        }

        if (brought && joined.Stations.Count != stations.Count + added)
        {
            Find(JoinCodes.SurveyNameTaken, file: copied);
        }

        if (ownFixes != JoinRequest.OwnFixesKeep && brought && joined.Snapshot.Fixes.Any(f => f.File == copied))
        {
            throw new JoinRefusal(JoinCodes.Unexpected, copied);
        }

        CheckHeld(stations.Keys, joined, copied);
        CheckSystems(before, joined.Snapshot);
        reveals = SensitiveDataScan.ScanNew(before, joined.Snapshot).RevealsLocation;
    }

    /// <summary>The limits the two sides together were held to, with room for the lines that tie them.</summary>
    private JoinLimits WithTheJoin() => limits with { ReadWords = limits.ReadWords + (2 * JoinRequest.MaxBytes) };

    /// <summary>
    /// Whether each piece of the new survey is held: tied to the project, or by a position of its own.
    /// And whether it is held by both, or by positions alone.
    /// </summary>
    private void CheckHeld(IEnumerable<string> before, JoinSide joined, string copied)
    {
        var pieces = new JoinPieces(joined.Snapshot);
        var theirs = before.Select(pieces.Of).ToHashSet(StringComparer.Ordinal);
        var ours = joined.Stations.Values.Where(s => s.File == copied && s.Shots > 0).Select(s => pieces.Of(s.Name)).ToHashSet(StringComparer.Ordinal);
        var own = joined.Snapshot.Fixes
            .Where(f => f.File == copied || written.Any(w => w.Tie.Asked.Kind == JoinTie.Fix && w.File == f.File && w.Tie.Stations[0] == f.Station))
            .Select(f => pieces.Of(f.Station))
            .ToHashSet(StringComparer.Ordinal);
        if (ours.Any(p => !theirs.Contains(p) && !own.Contains(p)))
        {
            Find(JoinCodes.NotConnected);
        }

        if (own.Overlaps(theirs))
        {
            Find(JoinCodes.TwoControls);
        }
        else if (own.Count > 0 && !ours.Overlaps(theirs))
        {
            Find(JoinCodes.PlacedOnly);
        }
    }

    /// <summary>Some fixed points in a coordinate system and some in none is refused by the compiler; reported when the join brought it about.</summary>
    private void CheckSystems(SurveySnapshot before, SurveySnapshot joined)
    {
        static bool Mixed(SurveySnapshot s) =>
            s.Fixes.Any(f => SensitiveDataScan.IsRealCoordinateSystem(f.Cs)) && s.Fixes.Any(f => !SensitiveDataScan.IsRealCoordinateSystem(f.Cs));
        if (Mixed(joined) && !Mixed(before))
        {
            Find(JoinCodes.CsMixed);
        }
    }

    private static JoinFileChange Describe(JoinChangedFile file)
    {
        var after = Lines(file.After);
        return new JoinFileChange(file.Path, file.Before is null, file.After.Length, file.Before is null ? after : after - Lines(file.Before), 0);

        static int Lines(byte[] bytes) => bytes.AsSpan().Count((byte)'\n') + (bytes.Length > 0 && bytes[^1] != '\n' ? 1 : 0);
    }

    private static ImmutableArray<string> Common(ImmutableArray<string> a, ImmutableArray<string> b)
    {
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        return a[..i];
    }

    private void FindOf(LinkWarningCode code, string field, Spot spot)
    {
        var ours = code switch
        {
            LinkWarningCode.ScopeNotAncestor => JoinCodes.PlaceOutside,
            LinkWarningCode.ScopeNotFound => JoinCodes.PlaceGone,
            LinkWarningCode.UnterminatedBlock => JoinCodes.FileBroken,
            _ => null,
        };
        if (ours is not null)
        {
            Find(ours, field, spot.File, spot.Place.Survey);
        }
    }

    private void Find(string code, string? field = null, string? file = null, string? name = null) =>
        findings.Add(JoinFindings.Of(code, field, file, name));
}

/// <summary>The pieces of a survey that shots and ties hold together, each named by one of its stations.</summary>
internal sealed class JoinPieces
{
    private readonly Dictionary<string, string> above = new(StringComparer.Ordinal);

    public JoinPieces(SurveySnapshot survey)
    {
        foreach (var shot in survey.Shots)
        {
            if (!shot.IsSplay && shot.From is { } from && shot.To is { } to)
            {
                Unite(from, to);
            }
        }

        foreach (var tie in survey.Equates)
        {
            for (var i = 1; i < tie.Stations.Length; i++)
            {
                Unite(tie.Stations[0], tie.Stations[i]);
            }
        }
    }

    public string Of(string station)
    {
        var top = station;
        while (above.TryGetValue(top, out var next))
        {
            top = next;
        }

        while (above.TryGetValue(station, out var next) && next != top)
        {
            above[station] = top;
            station = next;
        }

        return top;
    }

    private void Unite(string a, string b)
    {
        var (x, y) = (Of(a), Of(b));
        if (x != y)
        {
            above[x] = y;
        }
    }
}
