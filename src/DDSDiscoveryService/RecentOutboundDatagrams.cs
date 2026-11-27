using System.Security.Cryptography;

namespace DDSDiscoveryService;

public sealed class RecentOutboundDatagrams
{
    private readonly object _gate = new();
    private readonly TimeSpan _retention;
    private readonly int _capacity;
    private readonly Dictionary<DatagramKey, DateTimeOffset> _entries = [];
    private readonly Queue<TimedDatagramKey> _order = [];

    public RecentOutboundDatagrams(TimeSpan? retention = null, int capacity = 65_536)
    {
        _retention = retention ?? TimeSpan.FromSeconds(1);
        _capacity = Math.Max(1, capacity);
    }

    public void Record(int domainId, ReadOnlySpan<byte> payload, DateTimeOffset now)
    {
        var key = CreateKey(domainId, payload);
        lock (_gate)
        {
            PruneLocked(now);
            _entries[key] = now;
            _order.Enqueue(new TimedDatagramKey(key, now));
            TrimToCapacityLocked();
        }
    }

    public bool WasRecentlySent(int domainId, ReadOnlySpan<byte> payload, DateTimeOffset now)
    {
        var key = CreateKey(domainId, payload);
        lock (_gate)
        {
            PruneLocked(now);
            return _entries.TryGetValue(key, out var sentAt)
                && now - sentAt <= _retention;
        }
    }

    private void PruneLocked(DateTimeOffset now)
    {
        var cutoff = now - _retention;
        while (_order.TryPeek(out var item) && item.RecordedAt < cutoff)
        {
            _order.Dequeue();
            if (_entries.TryGetValue(item.Key, out var current) && current == item.RecordedAt)
                _entries.Remove(item.Key);
        }
    }

    private void TrimToCapacityLocked()
    {
        while (_entries.Count > _capacity && _order.TryDequeue(out var item))
        {
            if (_entries.TryGetValue(item.Key, out var current) && current == item.RecordedAt)
                _entries.Remove(item.Key);
        }
    }

    private static DatagramKey CreateKey(int domainId, ReadOnlySpan<byte> payload)
        => new(domainId, Convert.ToHexString(SHA256.HashData(payload)));

    private readonly record struct DatagramKey(int DomainId, string Hash);
    private readonly record struct TimedDatagramKey(DatagramKey Key, DateTimeOffset RecordedAt);
}
