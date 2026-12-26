using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

/// <summary>
/// Finds out which things of two lists are the same ones. Nothing in the files numbers them, but they keep their order
/// when something else is added or deleted. So those that did not change show where the others belong.
/// </summary>
internal static class ListMatcher
{
    /// <summary>A longer comparison takes too much memory. No map of the game gets near it.</summary>
    private const int MostCells = 9_000_000;

    /// <param name="keyOf">What never changes. Only things with the same key can be the same one.</param>
    /// <param name="stateOf">Everything that can change.</param>
    /// <param name="placeOf">Where it is, to tell apart several that changed together.</param>
    /// <returns>
    /// The changed ones in pairs. A thing without a partner was deleted or added. That is also the answer when it is not
    /// certain which one became which.
    /// </returns>
    public static IReadOnlyList<(T? Before, T? Now)> FindChanges<T, TKey>(
        IReadOnlyList<T> before,
        IReadOnlyList<T> now,
        Func<T, TKey> keyOf,
        Func<T, object> stateOf,
        Func<T, Vector3?> placeOf)
        where T : class
        where TKey : notnull
    {
        var left = before.ToLookup(keyOf);
        var right = now.ToLookup(keyOf);
        return left.Select(group => group.Key).Union(right.Select(group => group.Key))
            .SelectMany(key => Compare(left[key].ToArray(), right[key].ToArray(), stateOf, placeOf))
            .ToArray();
    }

    /// <summary>Pairs what was deleted here and added there, where a different key shows that it is the same thing.</summary>
    /// <param name="keyOf">Null for things that cannot be paired.</param>
    /// <param name="mustBeOnly">Leaves out keys that several things have.</param>
    public static IReadOnlyList<(T? Before, T? Now)> PairAgain<T>(
        IReadOnlyList<(T? Before, T? Now)> changes, Func<T, object?> keyOf, bool mustBeOnly)
        where T : class
    {
        var deleted = changes.Where(change => change.Now == null).Select(change => change.Before!).ToLookup(keyOf);
        var added = changes.Where(change => change.Before == null).Select(change => change.Now!).ToLookup(keyOf);
        var partners = new Dictionary<T, T>(ReferenceEqualityComparer.Instance);
        foreach (var group in deleted.Where(group => group.Key != null))
        {
            var others = added[group.Key].ToArray();
            if (mustBeOnly && (others.Length != 1 || group.Count() != 1))
            {
                continue;
            }
            foreach (var (one, other) in group.Zip(others))
            {
                partners[one] = other;
            }
        }
        var taken = partners.Values.ToHashSet<T>(ReferenceEqualityComparer.Instance);
        return changes
            .Where(change => change.Before != null || !taken.Contains(change.Now!))
            .Select(change => change.Now == null && partners.TryGetValue(change.Before!, out var partner)
                ? (change.Before, partner)
                : change)
            .ToArray();
    }

    private static IEnumerable<(T? Before, T? Now)> Compare<T>(
        T[] before, T[] now, Func<T, object> stateOf, Func<T, Vector3?> placeOf)
        where T : class
    {
        var left = before.Select(stateOf).ToArray();
        var right = now.Select(stateOf).ToArray();
        var start = 0;
        while (start < left.Length && start < right.Length && left[start].Equals(right[start]))
        {
            start++;
        }
        var (leftEnd, rightEnd) = (left.Length, right.Length);
        while (leftEnd > start && rightEnd > start && left[leftEnd - 1].Equals(right[rightEnd - 1]))
        {
            leftEnd--;
            rightEnd--;
        }

        // What did not change divides the rest into gaps, and nothing goes from one gap to another.
        var (gapLeft, gapRight) = (start, start);
        foreach (var (same, partner) in FindUnchanged(left, right, start, leftEnd, rightEnd).Append((leftEnd, rightEnd)))
        {
            foreach (var change in CompareGap(before[gapLeft..same], now[gapRight..partner], placeOf))
            {
                yield return change;
            }
            (gapLeft, gapRight) = (same + 1, partner + 1);
        }
    }

    /// <summary>The longest common subsequence.</summary>
    private static IEnumerable<(int Before, int Now)> FindUnchanged(
        object[] left, object[] right, int start, int leftEnd, int rightEnd)
    {
        var (rows, columns) = (leftEnd - start, rightEnd - start);
        if (rows == 0 || columns == 0)
        {
            yield break;
        }
        if ((long)rows * columns > MostCells)
        {
            throw new InvalidOperationException("There are too many changes to tell them apart.");
        }
        var lengths = new int[rows + 1, columns + 1];
        for (var row = rows - 1; row >= 0; row--)
        {
            for (var column = columns - 1; column >= 0; column--)
            {
                lengths[row, column] = left[start + row].Equals(right[start + column])
                    ? lengths[row + 1, column + 1] + 1
                    : Math.Max(lengths[row + 1, column], lengths[row, column + 1]);
            }
        }
        for (int row = 0, column = 0; row < rows && column < columns;)
        {
            if (left[start + row].Equals(right[start + column]))
            {
                yield return (start + row++, start + column++);
            }
            else if (lengths[row + 1, column] >= lengths[row, column + 1])
            {
                row++;
            }
            else
            {
                column++;
            }
        }
    }

    private static IEnumerable<(T? Before, T? Now)> CompareGap<T>(T[] before, T[] now, Func<T, Vector3?> placeOf)
        where T : class
    {
        // What is still at its place is the same thing, and divides the gap again.
        var (left, right) = (0, 0);
        foreach (var (same, partner) in FindUnmoved(before, now, placeOf))
        {
            foreach (var change in CompareMoved(before[left..same], now[right..partner], placeOf))
            {
                yield return change;
            }
            yield return (before[same], now[partner]);
            (left, right) = (same + 1, partner + 1);
        }
        foreach (var change in CompareMoved(before[left..], now[right..], placeOf))
        {
            yield return change;
        }
    }

    private static IEnumerable<(int Before, int Now)> FindUnmoved<T>(T[] before, T[] now, Func<T, Vector3?> placeOf)
    {
        var places = before.Select(placeOf).ToArray();
        var others = now.Select(placeOf).ToArray();
        var last = -1;
        for (var index = 0; index < places.Length; index++)
        {
            if (places[index] is { } place && places.Count(other => other == place) == 1 &&
                others.Count(other => other == place) == 1 && Array.IndexOf(others, place) is var partner && partner > last)
            {
                yield return (index, partner);
                last = partner;
            }
        }
    }

    private static IEnumerable<(T? Before, T? Now)> CompareMoved<T>(T[] before, T[] now, Func<T, Vector3?> placeOf)
        where T : class =>
        before.Length == now.Length && (before.Length == 1 || AreNearest(before, now, placeOf))
            ? before.Zip(now, (one, other) => ((T?)one, (T?)other))
            : before.Select(item => ((T?)item, (T?)null)).Concat(now.Select(item => ((T?)null, (T?)item)));

    /// <summary>
    /// Whether everything is closer to its partner than to any other. If not, something else may have been deleted here
    /// and added there.
    /// </summary>
    private static bool AreNearest<T>(T[] before, T[] now, Func<T, Vector3?> placeOf)
    {
        var places = now.Select(placeOf).ToArray();
        for (var index = 0; index < before.Length; index++)
        {
            if (placeOf(before[index]) is not { } place || places[index] is not { } partner)
            {
                return false;
            }
            var distance = Vector3.DistanceSquared(place, partner);
            if (places.Where((_, other) => other != index)
                .Any(other => other is not { } position || Vector3.DistanceSquared(place, position) <= distance))
            {
                return false;
            }
        }
        return true;
    }
}
