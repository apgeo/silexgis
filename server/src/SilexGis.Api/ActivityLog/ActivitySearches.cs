// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Filters;
using SilexGis.Infrastructure.Activity;

namespace SilexGis.Api.ActivityLog;

/// <summary>
/// Turns the requests a search box sends while somebody types into the one search they made. A box
/// asks again every few letters, so each request holds words that are either on their way to
/// something longer or being taken back; what is kept is the words that were still standing a few
/// seconds later, or that were given up for different ones.
/// </summary>
/// <remarks>
/// Told apart by who asks, the browser tab and the route, so two boxes never complete each other.
/// The same words again from the same place within half an hour — the next page of the results, a
/// list refreshing itself — are the search already kept. Held in memory for the few seconds it takes;
/// a process that stops loses the searches being typed at that moment.
/// </remarks>
public sealed class ActivitySearches(ActivityQueue queue, TimeProvider time) : IDisposable
{
    /// <summary>What is kept of one search. Longer words are cut: this is a log, not a store of texts.</summary>
    public const int MaxLength = 200;

    private const int MaxRemembered = 5_000;
    private static readonly TimeSpan SettlesAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SameSearchFor = TimeSpan.FromMinutes(30);

    private readonly Lock gate = new();
    private readonly Dictionary<Box, Typing> typing = [];
    private readonly Dictionary<Box, (string Words, DateTimeOffset At)> kept = [];

    /// <summary>One request's words. <paramref name="act"/> is the row they become when they stand.</summary>
    public void Heard(string words, ActivityRecord act)
    {
        var box = new Box(act.Who, act.Tab, act.Operation);
        lock (gate)
        {
            if (kept.TryGetValue(box, out var last)
                && string.Equals(last.Words, words, StringComparison.OrdinalIgnoreCase)
                && act.At - last.At < SameSearchFor)
            {
                // Typed back to where it was, or merely asked again. Anything half-typed since is
                // on the way back to these words and is nothing of its own.
                kept[box] = (words, act.At);
                if (typing.Remove(box, out var abandoned)) abandoned.Timer.Dispose();
                return;
            }

            if (typing.TryGetValue(box, out var open))
            {
                if (words.StartsWith(open.Latest, StringComparison.OrdinalIgnoreCase))
                {
                    // Still being typed, or put right after being taken back a little.
                    open.Longest = words;
                    open.Act = act;
                }
                else if (!open.Latest.StartsWith(words, StringComparison.OrdinalIgnoreCase))
                {
                    // Different words: the ones before them were a search of their own.
                    Keep(box, open);
                    open.Longest = words;
                    open.Act = act;
                }

                open.Latest = words;
                open.Timer.Change(SettlesAfter, Timeout.InfiniteTimeSpan);
                return;
            }

            var started = new Typing { Longest = words, Latest = words, Act = act };
            started.Timer = time.CreateTimer(_ => Settle(box, started), null, SettlesAfter, Timeout.InfiniteTimeSpan);
            typing[box] = started;
        }
    }

    /// <summary>Takes every search being typed as finished. For tests, which read the log right after a request.</summary>
    public void SettleAll()
    {
        lock (gate)
        {
            foreach (var (box, open) in typing)
            {
                open.Timer.Dispose();
                Keep(box, open);
            }

            typing.Clear();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var open in typing.Values) open.Timer.Dispose();
            typing.Clear();
        }
    }

    /// <summary>
    /// The words as the log keeps them, or null when there are none: one line, trimmed and cut.
    /// Control characters go because the database's JSON refuses some of them, and a refused row
    /// would take the whole batch it is written in with it.
    /// </summary>
    public static string? WordsOf(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        var words = new StringBuilder();
        foreach (var rune in typed.Trim().EnumerateRunes())
        {
            if (words.Length + rune.Utf16SequenceLength > MaxLength) break;
            words.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        }

        var text = words.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>The texts somebody typed into a filter's conditions, joined; null when it holds none.</summary>
    public static string? WordsOf(FilterDocument document)
    {
        var texts = new List<string>();
        var left = new Stack<FilterNode>(document.Scope.Where(s => s.Where is not null).Select(s => s.Where!));
        while (left.TryPop(out var node))
        {
            if (node is ConditionNode condition)
            {
                texts.AddRange(condition.Values.OfType<TextValue>().Select(v => v.Value));
            }

            foreach (var child in node.Children) left.Push(child);
        }

        // The same words asked of several kinds of record are one text.
        return WordsOf(string.Join(" · ", texts.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal)));
    }

    private void Settle(Box box, Typing open)
    {
        lock (gate)
        {
            // Changed hands between the timer firing and the lock: then it is not this one's to end.
            if (!typing.TryGetValue(box, out var current) || !ReferenceEquals(current, open)) return;
            typing.Remove(box);
            open.Timer.Dispose();
            Keep(box, open);
        }
    }

    private void Keep(Box box, Typing open)
    {
        kept[box] = (open.Longest, open.Act.At);
        queue.Enqueue(open.Act with { Data = JsonSerializer.Serialize(new { words = open.Longest }) });
        if (kept.Count <= MaxRemembered) return;

        var now = time.GetUtcNow();
        foreach (var old in kept.Where(k => now - k.Value.At > SameSearchFor).Select(k => k.Key).ToList())
        {
            kept.Remove(old);
        }

        if (kept.Count > MaxRemembered) kept.Clear();
    }

    private readonly record struct Box(ActivityWho Who, short? Tab, string Operation);

    private sealed class Typing
    {
        /// <summary>What would be kept now: the words before any were taken back.</summary>
        public required string Longest { get; set; }

        /// <summary>What the last request held.</summary>
        public required string Latest { get; set; }

        public required ActivityRecord Act { get; set; }

        public ITimer Timer { get; set; } = null!;
    }
}
