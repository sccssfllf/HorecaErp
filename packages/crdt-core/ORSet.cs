using System.Text.Json.Serialization;

namespace HoReCa.CrdtCore;

/// <summary>
/// Element in an Observed-Remove Set (OR-Set).
/// </summary>
public record ORSetElement<T>
{
    public Guid Tag { get; init; }
    public T Value { get; init; }
    public long Timestamp { get; init; }
    public string ClientId { get; init; }

    [JsonConstructor]
    public ORSetElement(Guid tag, T value, long timestamp, string clientId)
    {
        Tag = tag;
        Value = value;
        Timestamp = timestamp;
        ClientId = clientId;
    }
}

/// <summary>
/// Serialized DTO representing the state of an OR-Set.
/// </summary>
public record ORSetState<T>(
    IReadOnlyList<ORSetElement<T>> AddSet,
    IReadOnlyList<Guid> RemoveSet
);

/// <summary>
/// Conflict-free Replicated Data Type: Observed-Remove Set (OR-Set).
/// Provides monotonic semilattice join (Merge) satisfying:
/// Commutativity: A ⊔ B = B ⊔ A
/// Associativity: (A ⊔ B) ⊔ C = A ⊔ (B ⊔ C)
/// Idempotence: A ⊔ A = A
/// Thread-safe for concurrent read, write, and merge operations.
/// </summary>
public class ORSet<T>
{
    private readonly object _syncLock = new();
    private readonly Dictionary<Guid, ORSetElement<T>> _addSet = new();
    private readonly HashSet<Guid> _removeSet = new();

    public ORSet()
    {
    }

    public ORSet(ORSetState<T> state)
    {
        if (state == null) throw new ArgumentNullException(nameof(state));
        foreach (var elem in state.AddSet)
        {
            _addSet[elem.Tag] = elem;
        }
        foreach (var tag in state.RemoveSet)
        {
            _removeSet.Add(tag);
        }
    }

    /// <summary>
    /// Adds an element with a unique tag and client metadata.
    /// </summary>
    public Guid Add(T value, string clientId, Guid? customTag = null, long? customTimestamp = null)
    {
        if (clientId == null) throw new ArgumentNullException(nameof(clientId));

        var tag = customTag ?? Guid.NewGuid();
        var timestamp = customTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var element = new ORSetElement<T>(tag, value, timestamp, clientId);

        lock (_syncLock)
        {
            _addSet[tag] = element;
        }

        return tag;
    }

    /// <summary>
    /// Removes an element by its unique tag.
    /// </summary>
    public bool Remove(Guid tag)
    {
        lock (_syncLock)
        {
            // In OR-Set, we record the tag in the remove-set if it was observed
            if (_addSet.ContainsKey(tag))
            {
                return _removeSet.Add(tag);
            }
            return false;
        }
    }

    /// <summary>
    /// Removes all visible occurrences matching the given value.
    /// </summary>
    public int Remove(T value)
    {
        var comparer = EqualityComparer<T>.Default;
        lock (_syncLock)
        {
            var matchingTags = _addSet.Values
                .Where(e => !_removeSet.Contains(e.Tag) && comparer.Equals(e.Value, value))
                .Select(e => e.Tag)
                .ToList();

            foreach (var tag in matchingTags)
            {
                _removeSet.Add(tag);
            }

            return matchingTags.Count;
        }
    }

    /// <summary>
    /// Checks if a visible element with the given tag exists.
    /// </summary>
    public bool ContainsTag(Guid tag)
    {
        lock (_syncLock)
        {
            return _addSet.ContainsKey(tag) && !_removeSet.Contains(tag);
        }
    }

    /// <summary>
    /// Checks if a visible element with the given value exists.
    /// </summary>
    public bool Contains(T value)
    {
        var comparer = EqualityComparer<T>.Default;
        lock (_syncLock)
        {
            return _addSet.Values.Any(e => !_removeSet.Contains(e.Tag) && comparer.Equals(e.Value, value));
        }
    }

    /// <summary>
    /// Returns all visible elements (added and not removed).
    /// </summary>
    public IReadOnlyList<ORSetElement<T>> GetVisibleElements()
    {
        lock (_syncLock)
        {
            return _addSet.Values
                .Where(e => !_removeSet.Contains(e.Tag))
                .ToList();
        }
    }

    /// <summary>
    /// Returns all visible values.
    /// </summary>
    public IReadOnlyList<T> GetVisibleValues()
    {
        lock (_syncLock)
        {
            return _addSet.Values
                .Where(e => !_removeSet.Contains(e.Tag))
                .Select(e => e.Value)
                .ToList();
        }
    }

    /// <summary>
    /// Exports current state snapshot for synchronization or serialization.
    /// </summary>
    public ORSetState<T> GetState()
    {
        lock (_syncLock)
        {
            return new ORSetState<T>(
                AddSet: _addSet.Values.ToList(),
                RemoveSet: _removeSet.ToList()
            );
        }
    }

    /// <summary>
    /// Merges state from another OR-Set instance (Union of AddSets and RemoveSets).
    /// </summary>
    public void Merge(ORSet<T> other)
    {
        if (other == null) throw new ArgumentNullException(nameof(other));
        var otherState = other.GetState();
        ApplyState(otherState);
    }

    /// <summary>
    /// Merges state from an exported state DTO.
    /// </summary>
    public void ApplyState(ORSetState<T> state)
    {
        if (state == null) throw new ArgumentNullException(nameof(state));

        lock (_syncLock)
        {
            foreach (var elem in state.AddSet)
            {
                if (!_addSet.ContainsKey(elem.Tag))
                {
                    _addSet[elem.Tag] = elem;
                }
            }

            foreach (var tag in state.RemoveSet)
            {
                _removeSet.Add(tag);
            }
        }
    }

    /// <summary>
    /// Creates a cloned independent copy of this OR-Set.
    /// </summary>
    public ORSet<T> Clone()
    {
        return new ORSet<T>(GetState());
    }

    /// <summary>
    /// Verifies if this CRDT state is identical to another (same AddSet and RemoveSet tags).
    /// </summary>
    public bool StateEquals(ORSet<T> other)
    {
        if (other == null) return false;

        var s1 = GetState();
        var s2 = other.GetState();

        if (s1.AddSet.Count != s2.AddSet.Count || s1.RemoveSet.Count != s2.RemoveSet.Count)
        {
            return false;
        }

        var s1AddTags = new HashSet<Guid>(s1.AddSet.Select(e => e.Tag));
        var s2AddTags = new HashSet<Guid>(s2.AddSet.Select(e => e.Tag));
        if (!s1AddTags.SetEquals(s2AddTags))
        {
            return false;
        }

        var s1RemTags = new HashSet<Guid>(s1.RemoveSet);
        var s2RemTags = new HashSet<Guid>(s2.RemoveSet);
        return s1RemTags.SetEquals(s2RemTags);
    }
}
