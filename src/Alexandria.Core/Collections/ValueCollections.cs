using System.Collections;

namespace Alexandria.Core;

/// <summary>
/// An immutable set with value equality, held in ascending order, so that two sets with the same
/// members are equal and print the same whatever order they were built in. Used for purge
/// scopes, dependencies, blob hashes and the grow-only sets of R-4, and by observations that two
/// sites are expected to agree on. Its element type's comparison must agree with its equality:
/// two elements that compare as equal but are not equal are refused, never silently collapsed.
/// </summary>
public sealed class ValueSet<T> : IReadOnlyCollection<T>, IEquatable<ValueSet<T>>
    where T : IComparable<T>
{
    private readonly T[] _items;

    public ValueSet(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sorted = items.ToArray();
        Array.Sort(sorted, static (a, b) => a.CompareTo(b));
        var distinct = new List<T>(sorted.Length);
        foreach (var item in sorted)
        {
            if (distinct.Count != 0 && distinct[^1].CompareTo(item) == 0)
            {
                if (!EqualityComparer<T>.Default.Equals(distinct[^1], item))
                {
                    throw new ArgumentException(
                        $"{distinct[^1]} and {item} compare as equal but are not equal.", nameof(items));
                }

                continue;
            }

            distinct.Add(item);
        }

        _items = [.. distinct];
    }

    public static ValueSet<T> Empty { get; } = new([]);

    public int Count => _items.Length;

    public bool Contains(T item) =>
        Array.BinarySearch(_items, item, Comparer<T>.Create(static (a, b) => a.CompareTo(b))) >= 0;

    public ValueSet<T> Add(T item) => new(_items.Append(item));

    public ValueSet<T> Union(IEnumerable<T> other) => new(_items.Concat(other));

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ValueSet<T>? other) =>
        other is not null && _items.AsSpan().SequenceEqual(other._items, EqualityComparer<T>.Default);

    public override bool Equals(object? obj) => Equals(obj as ValueSet<T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => "{" + string.Join(", ", _items) + "}";
}

/// <summary>An immutable list with value equality: equal when the same items are in the same order.</summary>
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>
{
    private readonly T[] _items;

    public ValueList(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items.ToArray();
    }

    public static ValueList<T> Empty { get; } = new([]);

    public int Count => _items.Length;

    public T this[int index] => _items[index];

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ValueList<T>? other) =>
        other is not null && _items.AsSpan().SequenceEqual(other._items, EqualityComparer<T>.Default);

    public override bool Equals(object? obj) => Equals(obj as ValueList<T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => "[" + string.Join(", ", _items) + "]";
}

/// <summary>
/// An immutable map with value equality, held in ascending key order. Used for per-key-maximum
/// maps such as the retired-incarnation map (I-3) and for observations keyed by identifier.
/// </summary>
public sealed class ValueMap<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>, IEquatable<ValueMap<TKey, TValue>>
    where TKey : IComparable<TKey>
{
    private readonly KeyValuePair<TKey, TValue>[] _entries;

    public ValueMap(IEnumerable<KeyValuePair<TKey, TValue>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sorted = entries.ToArray();
        Array.Sort(sorted, static (a, b) => a.Key.CompareTo(b.Key));
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i - 1].Key.CompareTo(sorted[i].Key) == 0)
            {
                throw new ArgumentException($"Duplicate key {sorted[i].Key}.", nameof(entries));
            }
        }

        _entries = sorted;
    }

    public static ValueMap<TKey, TValue> Empty { get; } = new([]);

    public int Count => _entries.Length;

    public IEnumerable<TKey> Keys => _entries.Select(static e => e.Key);

    public IEnumerable<TValue> Values => _entries.Select(static e => e.Value);

    public TValue this[TKey key] =>
        TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"No entry for {key}.");

    public bool ContainsKey(TKey key) => IndexOf(key) >= 0;

    public bool TryGetValue(TKey key, out TValue value)
    {
        var index = IndexOf(key);
        value = index >= 0 ? _entries[index].Value : default!;
        return index >= 0;
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() =>
        ((IEnumerable<KeyValuePair<TKey, TValue>>)_entries).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ValueMap<TKey, TValue>? other)
    {
        if (other is null || other._entries.Length != _entries.Length)
        {
            return false;
        }

        for (var i = 0; i < _entries.Length; i++)
        {
            if (_entries[i].Key.CompareTo(other._entries[i].Key) != 0
                || !EqualityComparer<TValue>.Default.Equals(_entries[i].Value, other._entries[i].Value))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ValueMap<TKey, TValue>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var entry in _entries)
        {
            hash.Add(entry.Key);
            hash.Add(entry.Value);
        }

        return hash.ToHashCode();
    }

    public override string ToString() =>
        "{" + string.Join(", ", _entries.Select(static e => $"{e.Key}: {e.Value}")) + "}";

    private int IndexOf(TKey key)
    {
        var low = 0;
        var high = _entries.Length - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var comparison = _entries[mid].Key.CompareTo(key);
            if (comparison == 0)
            {
                return mid;
            }

            if (comparison < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return -1;
    }
}
