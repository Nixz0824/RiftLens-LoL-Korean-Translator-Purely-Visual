namespace RiftLens.Services;

/// <summary>
/// Thread-safe, bounded O(1) LRU cache with optional total-size budget.
/// Used to avoid repeated network synthesis and redundant LLM calls for
/// recurring short LoL chat lines and tactical voice callouts.
/// </summary>
internal sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _maxEntries;
    private readonly long _maxTotalBytes;
    private readonly Func<TValue, long>? _sizeSelector;
    private readonly Dictionary<TKey, LinkedListNode<CacheEntry>> _map;
    private readonly LinkedList<CacheEntry> _order = new();
    private readonly object _gate = new();
    private long _totalBytes;

    public LruCache(
        int maxEntries,
        long maxTotalBytes = long.MaxValue,
        Func<TValue, long>? sizeSelector = null,
        IEqualityComparer<TKey>? comparer = null)
    {
        _maxEntries = Math.Max(1, maxEntries);
        _maxTotalBytes = Math.Max(1, maxTotalBytes);
        _sizeSelector = sizeSelector;
        _map = new Dictionary<TKey, LinkedListNode<CacheEntry>>(_maxEntries, comparer);
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        var itemBytes = _sizeSelector is null ? 0L : Math.Max(0L, _sizeSelector(value));
        if (itemBytes > _maxTotalBytes)
        {
            return;
        }

        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _totalBytes -= existing.Value.Bytes;
                _order.Remove(existing);
                _map.Remove(key);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, value, itemBytes));
            _order.AddFirst(node);
            _map[key] = node;
            _totalBytes += itemBytes;

            while ((_map.Count > _maxEntries || _totalBytes > _maxTotalBytes) && _order.Last is not null)
            {
                var victim = _order.Last;
                _order.RemoveLast();
                _map.Remove(victim.Value.Key);
                _totalBytes -= victim.Value.Bytes;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _order.Clear();
            _totalBytes = 0;
        }
    }

    private readonly record struct CacheEntry(TKey Key, TValue Value, long Bytes);
}
