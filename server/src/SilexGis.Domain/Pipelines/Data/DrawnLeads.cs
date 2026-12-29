// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Data;

/// <summary>A station of a model as a list of continuations may name it.</summary>
/// <param name="Name">The station's name in the model, which identifies it.</param>
/// <param name="SurveyName">The survey the model gives it; null when the model gives none.</param>
/// <param name="Flagged">It carries the continuation flag.</param>
public sealed record ListedStation(string Name, string? SurveyName, bool Flagged);

/// <summary>A continuation drawn on a map, as a reading keeps it.</summary>
/// <param name="Text">What the surveyor wrote.</param>
/// <param name="ExploredM">How far it was explored without being surveyed.</param>
/// <param name="Survey">The survey as the list labels it.</param>
/// <param name="StationName">The station near it, by its name in the model; null when the model has not exactly one such station.</param>
public sealed record DrawnLead(string Text, decimal? ExploredM, string Survey, string? StationName);

/// <summary>What a list of continuations says, told apart: the drawn ones, and what is written beside the flagged stations.</summary>
/// <param name="Drawn">The drawn continuations, in the list's order, each once.</param>
/// <param name="StationTexts">The comment of each flagged station that has one, by its name in the model.</param>
public sealed record DrawnLeadsReading(IReadOnlyList<DrawnLead> Drawn, IReadOnlyDictionary<string, string> StationTexts);

/// <summary>A drawn continuation already kept, as a new reading finds it again.</summary>
/// <param name="Id">The row.</param>
/// <param name="Decided">Somebody decided about it.</param>
/// <param name="Text">Its text.</param>
/// <param name="Survey">Its survey's label.</param>
/// <param name="StationName">Its station.</param>
public sealed record KeptDrawnLead(Guid Id, bool Decided, string Text, string? Survey, string? StationName);

/// <summary>Reads a list of continuations against a model's stations, and finds again what was kept of an earlier one.</summary>
public static class DrawnLeads
{
    /// <summary>
    /// Finds each row's station in the model and tells the drawn continuations from the flagged
    /// stations' own rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The list labels a survey with its title, or with its full name written from the station up —
    /// <c>upper.north.cave</c> — when it has no title. A label two surveys share still finds the
    /// station when only one of them has one of that name; otherwise the station is not known,
    /// which is said rather than guessed.
    /// </para>
    /// <para>
    /// The list does not say which rows are drawn. It writes them first, though, and then one row
    /// for each flagged station; so every row up to the last that cannot be a flagged station's own
    /// is drawn. The one case this misreads is a list that ends in drawn rows at flagged
    /// stations that have no comment: their text is then given to that station's lead, which is the
    /// same place, and is not listed a second time.
    /// </para>
    /// </remarks>
    public static DrawnLeadsReading Read(IReadOnlyList<ContinuationRow> rows, SqlExport export, IReadOnlyCollection<ListedStation> stations)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(stations);
        var found = Stations(rows, export, stations);

        var lastDrawn = -1;
        var later = new HashSet<string>(StringComparer.Ordinal);
        for (var i = rows.Count - 1; i >= 0 && lastDrawn < 0; i--)
        {
            var certain = rows[i].Station.Length == 0 || (found[i] is { } station && (!station.Flagged || !later.Add(station.Name)));
            if (certain)
            {
                lastDrawn = i;
            }
        }

        var drawn = new List<DrawnLead>();
        var once = new HashSet<(string, string, string?)>();
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > lastDrawn && found[i] is { Flagged: true } own)
            {
                texts[own.Name] = rows[i].Text;
                continue;
            }

            // The same words at the same station twice — on the plan and on the extended elevation —
            // are one way on.
            if (once.Add((rows[i].Text, rows[i].Survey, found[i]?.Name)))
            {
                drawn.Add(new DrawnLead(rows[i].Text, rows[i].ExploredM, rows[i].Survey, found[i]?.Name));
            }
        }

        return new DrawnLeadsReading(drawn, texts);
    }

    /// <summary>
    /// Which kept row each drawn continuation is, by its index in <paramref name="drawn"/>; one with
    /// none is new, and a kept row no answer names is gone from the drawings.
    /// </summary>
    /// <remarks>
    /// The same text at the same station is the same one. A text whose station changed — the drawing
    /// gained a nearer station, or the station was renamed — is still the same one when its survey has
    /// it once, before and now. A changed text is a new one: nothing else tells two apart, and
    /// carrying a decision over to words nobody decided about would be a guess. Rows somebody
    /// decided about are matched first, so a decision is never lost to an undecided twin.
    /// </remarks>
    public static IReadOnlyDictionary<int, Guid> Match(IReadOnlyList<DrawnLead> drawn, IReadOnlyCollection<KeptDrawnLead> kept)
    {
        ArgumentNullException.ThrowIfNull(drawn);
        ArgumentNullException.ThrowIfNull(kept);
        var answer = new Dictionary<int, Guid>();
        var left = kept.OrderByDescending(k => k.Decided).ThenBy(k => k.Id).ToList();

        // With no station, the survey stands in its place.
        var exact = left.GroupBy(k => (k.Text, k.StationName, k.StationName is null ? k.Survey ?? "" : ""))
            .ToDictionary(g => g.Key, g => g.First());
        for (var i = 0; i < drawn.Count; i++)
        {
            var lead = drawn[i];
            if (exact.Remove((lead.Text, lead.StationName, lead.StationName is null ? lead.Survey : ""), out var same))
            {
                answer[i] = same.Id;
                left.Remove(same);
            }
        }

        var byText = left.GroupBy(k => (k.Text, k.Survey ?? "")).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var group in Enumerable.Range(0, drawn.Count).Where(i => !answer.ContainsKey(i)).GroupBy(i => (drawn[i].Text, drawn[i].Survey)).ToList())
        {
            if (group.Count() == 1 && byText.TryGetValue(group.Key, out var candidates) && candidates.Count == 1)
            {
                answer[group.First()] = candidates[0].Id;
            }
        }

        return answer;
    }

    /// <summary>For each row, the one station of the model it names, or null.</summary>
    private static ListedStation?[] Stations(IReadOnlyList<ContinuationRow> rows, SqlExport export, IReadOnlyCollection<ListedStation> stations)
    {
        var labels = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var survey in export.Surveys)
        {
            var label = string.IsNullOrWhiteSpace(survey.Title)
                ? string.Join('.', survey.Path.Split('.').Reverse())
                : Spaced(survey.Title);
            (labels.TryGetValue(label, out var paths) ? paths : labels[label] = new HashSet<string>(StringComparer.Ordinal)).Add(survey.Path);
        }

        var split = stations.Select(s => (Station: s, Parts: Split(s))).ToList();
        var pathOf = ModelSurveys.PathsOf(export, split.Select(s => s.Parts.Survey).Distinct(StringComparer.Ordinal));
        var byPlace = new Dictionary<(string Path, string Short), ListedStation?>();
        foreach (var (station, parts) in split)
        {
            if (pathOf.TryGetValue(parts.Survey, out var path))
            {
                byPlace[(path, parts.Short)] = byPlace.ContainsKey((path, parts.Short)) ? null : station;
            }
        }

        return [.. rows.Select(row =>
        {
            if (row.Station.Length == 0 || !labels.TryGetValue(row.Survey, out var paths))
            {
                return null;
            }

            var named = paths.Where(p => byPlace.ContainsKey((p, row.Station))).Take(2).ToList();
            return named.Count == 1 ? byPlace[(named[0], row.Station)] : null;
        })];
    }

    /// <summary>A station's survey and its name within it. The model's names are qualified with the survey they belong to.</summary>
    private static (string Survey, string Short) Split(ListedStation station)
    {
        if (station.SurveyName is { Length: > 0 } survey && station.Name.StartsWith(survey + ".", StringComparison.Ordinal))
        {
            return (survey, station.Name[(survey.Length + 1)..]);
        }

        var dot = station.Name.LastIndexOf('.');
        return dot < 0 ? ("", station.Name) : (station.Name[..dot], station.Name[(dot + 1)..]);
    }

    /// <summary>A title as the list's reader gives a label: one line, runs of white space made one.</summary>
    private static string Spaced(string title) => string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
