// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using Therion.Syntax;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>One <c>survey</c> of a side, where it is written.</summary>
/// <param name="Path">The names from the top down to it, its own the last, as a compiled model gives them.</param>
/// <param name="File">The file that opens it.</param>
/// <param name="Local">The names of the surveys around it in that file and its own, from the file's own top.</param>
/// <param name="Block">The survey as parsed.</param>
public sealed record OutlinedSurvey(ImmutableArray<string> Path, string File, ImmutableArray<string> Local, SurveyCommand Block)
{
    /// <summary>Its full name as Therion writes it, innermost first.</summary>
    public string Name => JoinNames.Survey(Path);
}

/// <summary>One <c>map</c> of a side.</summary>
/// <param name="Name">Its full name.</param>
/// <param name="Scope">The survey it is in, outermost name first.</param>
public sealed record OutlinedMap(string Name, ImmutableArray<string> Scope, string File, MapCommand Block);

/// <summary>One line that ties stations together.</summary>
/// <param name="Scope">The survey it is in, outermost name first.</param>
public sealed record OutlinedEquate(ImmutableArray<string> Scope, string File, EquateCommand Command);

/// <summary>One <c>input</c> line that brings a survey file in.</summary>
/// <param name="Scope">The survey it is in, outermost name first.</param>
/// <param name="Local">The names of the surveys around it in its own file, from the file's own top.</param>
/// <param name="Target">The file it brings in.</param>
public sealed record OutlinedInput(ImmutableArray<string> Scope, string File, ImmutableArray<string> Local, string Target, InputCommand Command);

/// <summary>One line that brings a drawing in.</summary>
/// <param name="Scope">The survey it is in, outermost name first.</param>
public sealed record OutlinedDrawing(ImmutableArray<string> Scope, string File, string Drawing);

/// <summary>
/// The surveys, maps and ties of one side with their full names, by going through its files the way
/// Therion does: every <c>input</c> read in the survey its line stands in.
/// </summary>
/// <remarks>
/// A survey that says <c>-namespace off</c> hands the stations, maps and drawings written in it to the
/// survey around it, which they are named by; a survey inside it keeps the whole path. How deep and
/// how often the files are gone through was held to its limits when they were scanned, and is counted
/// again here.
/// </remarks>
public sealed class JoinOutline
{
    private readonly JoinScan scan;
    private readonly JoinOpenings openings;
    private readonly List<OutlinedSurvey> surveys = [];
    private readonly List<OutlinedMap> maps = [];
    private readonly List<OutlinedEquate> equates = [];
    private readonly List<OutlinedInput> inputs = [];
    private readonly List<OutlinedDrawing> drawings = [];
    private readonly Dictionary<string, List<ImmutableArray<string>>> scopes = new(StringComparer.Ordinal);
    private readonly HashSet<string> open = new(StringComparer.Ordinal);

    /// <summary>The surveys, by their full names, that hand what is written in them to the one around them.</summary>
    private readonly HashSet<string> silent = new(StringComparer.Ordinal);

    private JoinOutline(JoinScan scan, JoinOpenings openings)
    {
        this.scan = scan;
        this.openings = openings;
    }

    public IReadOnlyList<OutlinedSurvey> Surveys => surveys;

    public IReadOnlyList<OutlinedMap> Maps => maps;

    public IReadOnlyList<OutlinedEquate> Equates => equates;

    public IReadOnlyList<OutlinedInput> Inputs => inputs;

    public IReadOnlyList<OutlinedDrawing> Drawings => drawings;

    /// <summary>The files read, each with the surveys its top level stands in, one for each time it is read.</summary>
    public IReadOnlyDictionary<string, List<ImmutableArray<string>>> Scopes => scopes;

    /// <exception cref="JoinRefusal">More is opened than the scan counted, or files open each other too deep.</exception>
    internal static JoinOutline Of(JoinScan scan, JoinOpenings openings)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var outline = new JoinOutline(scan, openings);
        openings.Open(scan.Entry);
        outline.Visit(scan.Entry, []);
        return outline;
    }

    /// <summary>
    /// The full name a reference written in the survey of <paramref name="scope"/> means:
    /// <c>12@inner.outer</c> goes down from there.
    /// </summary>
    public string Resolve(string reference, ImmutableArray<string> scope) =>
        NameOf(JoinNames.PointOf(reference), scope.AddRange(JoinNames.ScopeOf(reference)));

    /// <summary>The full name of what is written as <paramref name="point"/> in the survey of <paramref name="scope"/>.</summary>
    public string NameOf(string point, ImmutableArray<string> scope)
    {
        while (!scope.IsEmpty && silent.Contains(JoinNames.Survey(scope)))
        {
            scope = scope.RemoveAt(scope.Length - 1);
        }

        return JoinNames.Point(point, scope);
    }

    private void Visit(string path, ImmutableArray<string> scope)
    {
        if (!scan.Sources.TryGetValue(path, out var source) || !open.Add(path))
        {
            return;
        }

        if (!scopes.TryGetValue(path, out var read))
        {
            scopes[path] = read = [];
        }

        read.Add(scope);
        if (JoinScan.IsConfiguration(path))
        {
            // A configuration opens no survey of its own that a line could be put into.
            foreach (var command in source.Ast.Children.OfType<UnknownCommand>()
                .Where(c => c.Keyword.ToLowerInvariant() is "source" or "input" or "load"))
            {
                foreach (var token in TherionStrings.SplitArguments(command.RawArguments))
                {
                    Follow(token, source, scope);
                }
            }
        }
        else
        {
            Walk(source.Ast.Children, source, scope, []);
        }

        open.Remove(path);
    }

    private void Walk(ImmutableArray<TherionNode> nodes, JoinSource source, ImmutableArray<string> scope, ImmutableArray<string> local)
    {
        JoinOpenings.EnterLevel(source.Path);
        foreach (var node in nodes)
        {
            switch (node)
            {
                case SurveyCommand { Name.Length: > 0 } survey:
                    var inside = scope.Add(survey.Name);
                    if (HasNoNamespace(survey))
                    {
                        silent.Add(JoinNames.Survey(inside));
                    }

                    surveys.Add(new OutlinedSurvey(inside, source.Path, local.Add(survey.Name), survey));
                    Walk(survey.Children, source, inside, local.Add(survey.Name));
                    break;
                case GroupCommand group:
                    Walk(group.Children, source, scope, local);
                    break;
                case CentrelineCommand centreline:
                    equates.AddRange(Ties(centreline).Select(e => new OutlinedEquate(scope, source.Path, e)));
                    break;
                case MapCommand map:
                    maps.Add(new OutlinedMap(NameOf(map.Id, scope), scope, source.Path, map));
                    break;
                case EquateCommand equate:
                    equates.Add(new OutlinedEquate(scope, source.Path, equate));
                    break;
                case InputCommand input when !string.IsNullOrWhiteSpace(input.Path):
                    if (Follow(JoinReads.NameOf(input, source.Path), source, scope) is { } target)
                    {
                        inputs.Add(new OutlinedInput(scope, source.Path, local, target, input));
                    }

                    break;
            }
        }
    }

    /// <summary>Goes on in the file a line names; answers which survey file that is, or null when it is none of this side.</summary>
    private string? Follow(string name, JoinSource source, ImmutableArray<string> scope)
    {
        if (JoinReads.Resolve(name, source.FullPath, scan.Tree, scan.Root) is not { } target)
        {
            return null;
        }

        var relative = JoinScan.RelativeOf(scan.Root, target);
        openings.Open(relative);
        if (relative is not null)
        {
            if (JoinScan.IsDrawing(relative))
            {
                // One that is not there has nothing to be named by.
                if (scan.Tree.Has(relative))
                {
                    drawings.Add(new OutlinedDrawing(scope, source.Path, relative));
                }

                return null;
            }

            Visit(relative, scope);
            return relative;
        }

        return null;
    }

    private static IEnumerable<EquateCommand> Ties(BlockCommand block) =>
        block.Children.SelectMany(n => n is EquateCommand e ? [e] : n is GroupCommand g ? Ties(g) : []);

    private static bool HasNoNamespace(SurveyCommand survey)
    {
        var options = TherionStrings.SplitArguments(survey.OptionsRaw).ToList();
        for (var i = 0; i + 1 < options.Count; i++)
        {
            if (options[i].Equals("-namespace", StringComparison.OrdinalIgnoreCase))
            {
                return options[i + 1].Equals("off", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }
}

/// <summary>The two spellings of a full name: Therion's, <c>point@inner.outer</c>, and a compiled model's, <c>outer.inner.point</c>.</summary>
internal static class JoinNames
{
    /// <summary>A survey's full name, innermost first; empty for the top level.</summary>
    public static string Survey(ImmutableArray<string> path) => string.Join('.', path.Reverse());

    /// <summary>The name of a station, a map or a drawing in the survey of <paramref name="scope"/>.</summary>
    public static string Point(string point, ImmutableArray<string> scope) => scope.IsEmpty ? point : point + "@" + Survey(scope);

    /// <summary>A Therion name as a compiled model writes it.</summary>
    public static string ModelPath(string name)
    {
        var at = name.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? name : string.Join('.', name[(at + 1)..].Split('.').Reverse().Append(name[..at]));
    }

    /// <summary>The survey a full name of a station or a map is in, outermost name first.</summary>
    public static ImmutableArray<string> ScopeOf(string name)
    {
        var at = name.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? [] : [.. name[(at + 1)..].Split('.').Reverse()];
    }

    public static string PointOf(string name)
    {
        var at = name.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? name : name[..at];
    }

    /// <summary>How the full name is written in the survey of <paramref name="scope"/>; null when that survey is not around it.</summary>
    public static string? From(string name, ImmutableArray<string> scope)
    {
        var path = ScopeOf(name);
        return path.Length < scope.Length || !path.AsSpan(0, scope.Length).SequenceEqual(scope.AsSpan())
            ? null
            : Point(PointOf(name), path.RemoveRange(0, scope.Length));
    }
}
