// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>Puts things that need one another in an order each can be done in.</summary>
public static class NeedsOrder
{
    /// <summary>
    /// <paramref name="items"/> in an order in which each comes after those it needs, keeping the
    /// given order where nothing says otherwise; and those left over, which are in a circle or wait
    /// for one that is.
    /// </summary>
    public static (IReadOnlyList<T> Ordered, IReadOnlyList<T> Circular) Of<T>(
        IReadOnlyList<T> items, Func<T, string> id, Func<T, IReadOnlyList<string>> needs)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(needs);
        var ordered = new List<T>(items.Count);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var left = items.ToList();
        while (left.FirstOrDefault(i => needs(i).All(done.Contains)) is { } next)
        {
            ordered.Add(next);
            done.Add(id(next));
            left.Remove(next);
        }

        return (ordered, left);
    }
}
