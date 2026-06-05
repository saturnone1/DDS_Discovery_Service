using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;

namespace DDSDiscoveryService;

public sealed class EndpointRegistry
{
    private readonly DiscoveryOptions _options;
    private readonly ConcurrentDictionary<int, DomainShard> _domains = new();

    public EndpointRegistry(DiscoveryOptions options)
    {
        _options = options;
    }

    public UpsertResult UpsertLocal(int domainId, IPEndPoint endpoint, byte[] datagram, DateTimeOffset now)
        => GetShard(domainId).UpsertLocal(endpoint, datagram, now);

    public MergeResult MergeSnapshot(GossipSnapshot snapshot, DateTimeOffset now)
    {
        var changed = 0;
        foreach (var item in snapshot.Endpoints)
        {
            if (!IPAddress.TryParse(item.Address, out var address))
                continue;

            var datagrams = item.Datagrams
                .Where(datagram => RtpsPacket.HasRtpsMagic(datagram))
                .Take(_options.ReplayCachePerEndpoint)
                .Select(CachedDatagram.Create)
                .ToList();

            if (datagrams.Count == 0)
                continue;

            var endpoint = new IPEndPoint(address, item.Port);
            changed += GetShard(item.DomainId).Merge(endpoint, item, datagrams, snapshot.NodeId, now) ? 1 : 0;
        }

        return new MergeResult(changed);
    }

    public GossipSnapshot SnapshotForGossip(string nodeId, DateTimeOffset now)
    {
        var endpoints = _domains.Values
            .SelectMany(shard => shard.SnapshotForGossip(now))
            .ToArray();

        return new GossipSnapshot(nodeId, now.ToUnixTimeMilliseconds(), endpoints);
    }

    public IReadOnlyList<IPEndPoint> SnapshotTargetsExcept(int domainId, IPEndPoint source, DateTimeOffset now)
        => GetShard(domainId).SnapshotTargetsExcept(source, now);

    public int RemoveExpired(DateTimeOffset now)
        => _domains.Values.Sum(shard => shard.RemoveExpired(now));

    public int Count
        => _domains.Values.Sum(shard => shard.Count);

    public IReadOnlyList<DomainEndpointStats> SnapshotDomainStats(DateTimeOffset now)
        => _domains.Values
            .Select(shard => shard.SnapshotStats(now))
            .Where(stats => stats.EndpointCount > 0)
            .OrderBy(stats => stats.DomainId)
            .ToList();

    public RegistryDebugSnapshot SnapshotDebug(DateTimeOffset now)
        => new(
            now.ToUnixTimeMilliseconds(),
            _domains.Values
                .SelectMany(shard => shard.SnapshotDebug(now))
                .OrderBy(endpoint => endpoint.DomainId)
                .ThenBy(endpoint => endpoint.Address)
                .ThenBy(endpoint => endpoint.Port)
                .ToList());

    public RegistryDebugSnapshot SnapshotDebugDomain(DateTimeOffset now, int domainId)
    {
        if (!_domains.TryGetValue(domainId, out var shard))
            return new RegistryDebugSnapshot(now.ToUnixTimeMilliseconds(), []);

        return new RegistryDebugSnapshot(
            now.ToUnixTimeMilliseconds(),
            shard.SnapshotDebug(now)
                .OrderBy(endpoint => endpoint.Address)
                .ThenBy(endpoint => endpoint.Port)
                .ToList());
    }

    private DomainShard GetShard(int domainId)
        => _domains.GetOrAdd(domainId, id => new DomainShard(id, _options));

    private static IPEndPoint CloneEndpoint(IPEndPoint endpoint)
        => new(endpoint.Address, endpoint.Port);

    private sealed class DomainShard
    {
        private readonly int _domainId;
        private readonly DiscoveryOptions _options;
        private readonly object _gate = new();
        private readonly Dictionary<IPEndPoint, EndpointEntry> _endpoints = [];

        public DomainShard(int domainId, DiscoveryOptions options)
        {
            _domainId = domainId;
            _options = options;
        }

        public int Count
        {
            get
            {
                lock (_gate)
                    return _endpoints.Count;
            }
        }

        public UpsertResult UpsertLocal(IPEndPoint endpoint, byte[] datagram, DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                var isNew = !_endpoints.ContainsKey(endpoint);
                if (isNew && _options.MaxEndpointsPerDomain > 0 && _endpoints.Count >= _options.MaxEndpointsPerDomain)
                    EvictOldestLocked();

                var replayDatagrams = isNew
                    ? _endpoints.Values
                        .SelectMany(entry => entry.Datagrams)
                        .Select(cached => cached.ClonePayload())
                        .ToList()
                    : [];

                var cached = CachedDatagram.Create(datagram);
                var datagrams = BuildReplayCache(endpoint, cached);
                _endpoints[CloneEndpoint(endpoint)] = new EndpointEntry(
                    CloneEndpoint(endpoint),
                    now,
                    now.ToUnixTimeMilliseconds(),
                    datagrams,
                    "local",
                    _endpoints.TryGetValue(endpoint, out var existing) ? existing.PacketCount + 1 : 1);

                return new UpsertResult(isNew, replayDatagrams);
            }
        }

        public bool Merge(IPEndPoint endpoint, GossipEndpoint item, IReadOnlyList<CachedDatagram> datagrams, string originNode, DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                if (_endpoints.TryGetValue(endpoint, out var existing) && existing.Generation >= item.Generation)
                    return false;

                if (!_endpoints.ContainsKey(endpoint)
                    && _options.MaxEndpointsPerDomain > 0
                    && _endpoints.Count >= _options.MaxEndpointsPerDomain)
                {
                    EvictOldestLocked();
                }

                _endpoints[CloneEndpoint(endpoint)] = new EndpointEntry(
                    CloneEndpoint(endpoint),
                    DateTimeOffset.FromUnixTimeMilliseconds(item.LastSeenUnixMs),
                    item.Generation,
                    datagrams,
                    originNode,
                    item.PacketCount);
                return true;
            }
        }

        public IReadOnlyList<GossipEndpoint> SnapshotForGossip(DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                return _endpoints.Values
                    .Select(entry => new GossipEndpoint(
                        _domainId,
                        entry.Endpoint.Address.ToString(),
                        entry.Endpoint.Port,
                        entry.LastSeen.ToUnixTimeMilliseconds(),
                        entry.Generation,
                        entry.PacketCount,
                        entry.Datagrams.Select(datagram => datagram.ClonePayload()).ToArray(),
                        entry.Datagrams.Select(datagram => datagram.Hash).ToArray()))
                    .ToList();
            }
        }

        public IReadOnlyList<IPEndPoint> SnapshotTargetsExcept(IPEndPoint source, DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                return _endpoints.Values
                    .Where(entry => !entry.Endpoint.Equals(source))
                    .Select(entry => CloneEndpoint(entry.Endpoint))
                    .ToList();
            }
        }

        public int RemoveExpired(DateTimeOffset now)
        {
            lock (_gate)
                return RemoveExpiredLocked(now);
        }

        public DomainEndpointStats SnapshotStats(DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                return _endpoints.Count == 0
                    ? new DomainEndpointStats(_domainId, 0, 0, 0)
                    : new DomainEndpointStats(
                        _domainId,
                        _endpoints.Count,
                        _endpoints.Values.Sum(entry => entry.PacketCount),
                        _endpoints.Values.Max(entry => entry.LastSeen).ToUnixTimeMilliseconds());
            }
        }

        public IReadOnlyList<RegistryDebugEndpoint> SnapshotDebug(DateTimeOffset now)
        {
            lock (_gate)
            {
                RemoveExpiredLocked(now);
                return _endpoints.Values
                    .Select(entry => new RegistryDebugEndpoint(
                        _domainId,
                        entry.Endpoint.Address.ToString(),
                        entry.Endpoint.Port,
                        entry.LastSeen.ToUnixTimeMilliseconds(),
                        entry.Generation,
                        entry.PacketCount,
                        entry.Datagrams.Count,
                        entry.OriginNode))
                    .ToList();
            }
        }

        private IReadOnlyList<CachedDatagram> BuildReplayCache(IPEndPoint endpoint, CachedDatagram datagram)
        {
            if (_options.ReplayCachePerEndpoint <= 1 || !_endpoints.TryGetValue(endpoint, out var existing))
                return [datagram];

            return existing.Datagrams
                .Append(datagram)
                .TakeLast(_options.ReplayCachePerEndpoint)
                .ToList();
        }

        private int RemoveExpiredLocked(DateTimeOffset now)
        {
            var expired = _endpoints
                .Where(pair => now - pair.Value.LastSeen > _options.EndpointTtl)
                .Select(pair => pair.Key)
                .ToList();

            foreach (var endpoint in expired)
                _endpoints.Remove(endpoint);

            return expired.Count;
        }

        private void EvictOldestLocked()
        {
            var oldest = _endpoints
                .OrderBy(pair => pair.Value.LastSeen)
                .Select(pair => pair.Key)
                .FirstOrDefault();

            if (oldest is not null)
                _endpoints.Remove(oldest);
        }
    }

    private sealed record EndpointEntry(
        IPEndPoint Endpoint,
        DateTimeOffset LastSeen,
        long Generation,
        IReadOnlyList<CachedDatagram> Datagrams,
        string OriginNode,
        long PacketCount);

    private sealed record CachedDatagram(byte[] Payload, string Hash)
    {
        public static CachedDatagram Create(byte[] payload)
            => new(payload.ToArray(), Convert.ToHexString(SHA256.HashData(payload)));

        public byte[] ClonePayload()
            => Payload.ToArray();
    }
}

public sealed record UpsertResult(bool IsNewEndpoint, IReadOnlyList<byte[]> ReplayDatagrams);

public sealed record MergeResult(int ChangedEndpoints);

public sealed record GossipSnapshot(string NodeId, long CreatedUnixMs, IReadOnlyList<GossipEndpoint> Endpoints);

public sealed record GossipEndpoint(
    int DomainId,
    string Address,
    int Port,
    long LastSeenUnixMs,
    long Generation,
    long PacketCount,
    IReadOnlyList<byte[]> Datagrams,
    IReadOnlyList<string> DatagramHashes);

public sealed record DomainEndpointStats(int DomainId, int EndpointCount, long PacketCount, long LastPacketUnixMs);

public sealed record RegistryDebugSnapshot(long CreatedUnixMs, IReadOnlyList<RegistryDebugEndpoint> Endpoints);

public sealed record RegistryDebugEndpoint(
    int DomainId,
    string Address,
    int Port,
    long LastSeenUnixMs,
    long Generation,
    long PacketCount,
    int CachedDatagrams,
    string OriginNode);
