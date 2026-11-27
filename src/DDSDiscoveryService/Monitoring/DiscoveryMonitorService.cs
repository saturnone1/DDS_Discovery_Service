namespace DDSDiscoveryService.Monitoring;

public sealed class DiscoveryMonitorService
{
    private static readonly TimeSpan RelayReadyWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FailureReadyWindow = TimeSpan.FromSeconds(30);

    private readonly DiscoveryOptions _options;
    private readonly EndpointRegistry _registry;
    private readonly HealthState _health;
    private readonly IReadOnlyList<DomainListenPortSummary> _listenSummaries;
    private readonly IReadOnlyDictionary<int, DomainListenPortSummary> _listenSummariesByDomain;

    public DiscoveryMonitorService(
        DiscoveryOptions options,
        EndpointRegistry registry,
        HealthState health)
    {
        _options = options;
        _registry = registry;
        _health = health;
        _listenSummaries = BuildListenSummaries(options);
        _listenSummariesByDomain = _listenSummaries.ToDictionary(item => item.DomainId);
    }

    public DiscoveryMonitorSnapshot SnapshotStatus(DateTimeOffset now)
    {
        var health = _health.Snapshot();
        var ready = IsReady(health, now);
        var statsByDomain = _registry.SnapshotDomainStats(now).ToDictionary(item => item.DomainId);
        var backpressureByDomain = health.BackpressureByDomain;
        var domainIds = _options.Domains
            .Concat(statsByDomain.Keys)
            .Concat(backpressureByDomain.Keys)
            .Distinct()
            .Order()
            .ToArray();

        var domains = domainIds
            .Select(domainId =>
            {
                statsByDomain.TryGetValue(domainId, out var stats);
                backpressureByDomain.TryGetValue(domainId, out var backpressure);
                var lastPacketUnixMs = stats?.LastPacketUnixMs ?? 0;
                var lastPacketAgeMs = lastPacketUnixMs <= 0
                    ? -1
                    : Math.Max(0, now.ToUnixTimeMilliseconds() - lastPacketUnixMs);

                return new DomainMonitorStats(
                    domainId,
                    stats?.EndpointCount ?? 0,
                    stats?.PacketCount ?? 0,
                    lastPacketUnixMs,
                    lastPacketAgeMs,
                    backpressure,
                    ResolveListenSummary(domainId));
            })
            .ToArray();

        return new DiscoveryMonitorSnapshot(
            now.ToUnixTimeMilliseconds(),
            ready,
            health,
            domains,
            BuildOptionsSummary(_options, _listenSummaries));
    }

    private DomainListenPortSummary ResolveListenSummary(int domainId)
        => _listenSummariesByDomain.TryGetValue(domainId, out var summary)
            ? summary
            : BuildListenSummary(_options, domainId);

    public MonitorEndpointSnapshot SnapshotEndpoints(DateTimeOffset now, int? domain)
    {
        var snapshot = domain.HasValue
            ? _registry.SnapshotDebugDomain(now, domain.Value)
            : _registry.SnapshotDebug(now);

        return new MonitorEndpointSnapshot(snapshot.CreatedUnixMs, domain, snapshot.Endpoints);
    }

    public static bool IsReady(HealthSnapshot health, DateTimeOffset now)
    {
        var relayHealthy = health.LastRelayTick == DateTimeOffset.MinValue
            || now - health.LastRelayTick < RelayReadyWindow;
        var sendHealthy = health.LastSendFailure == DateTimeOffset.MinValue
            || now - health.LastSendFailure >= FailureReadyWindow;
        var queueHealthy = health.LastBackpressure == DateTimeOffset.MinValue
            || now - health.LastBackpressure >= FailureReadyWindow;
        return health.ListenersStarted && relayHealthy && sendHealthy && queueHealthy;
    }

    private static DiscoveryOptionsSummary BuildOptionsSummary(
        DiscoveryOptions options,
        IReadOnlyList<DomainListenPortSummary> listenSummaries)
    {
        return new DiscoveryOptionsSummary(
            options.BindAddress.ToString(),
            options.PeerPort,
            options.PeerServiceDns,
            options.GossipEnabled,
            options.PodName,
            options.PodIp?.ToString(),
            options.Domains,
            options.BasePort,
            options.DomainIdGain,
            options.ParticipantIdGain,
            options.BuiltinMulticastPortOffset,
            options.BuiltinUnicastPortOffset,
            options.ServiceParticipantIndex,
            options.TargetParticipantIndexStart,
            options.TargetParticipantIndexEnd,
            options.MulticastObserverEnabled,
            options.MulticastAddress.ToString(),
            listenSummaries.Sum(item => item.ListenPortCount),
            (int)options.EndpointTtl.TotalSeconds,
            options.ReplayCachePerEndpoint,
            options.MaxEndpointsPerDomain,
            options.MaxDatagramBytes,
            options.OutboundQueueCapacity,
            options.SendWorkerCount,
            options.SocketReceiveBufferBytes,
            options.SocketSendBufferBytes,
            (int)options.GossipInterval.TotalSeconds,
            (int)options.PeerResolveInterval.TotalSeconds,
            options.LogPackets,
            listenSummaries);
    }

    private static IReadOnlyList<DomainListenPortSummary> BuildListenSummaries(DiscoveryOptions options)
    {
        return options.Domains
            .Distinct()
            .Order()
            .Select(domainId => BuildListenSummary(options, domainId))
            .ToArray();
    }

    private static DomainListenPortSummary BuildListenSummary(DiscoveryOptions options, int domainId)
    {
        var multicast = options.MulticastObserverEnabled
            ? DiscoveryOptions.BuiltinMulticastPort(
                options.BasePort,
                options.DomainIdGain,
                domainId,
                options.BuiltinMulticastPortOffset)
            : (int?)null;
        var listenUnicast = options.ServiceUnicastPort(domainId);
        var unicastStart = DiscoveryOptions.BuiltinUnicastPort(
            options.BasePort,
            options.DomainIdGain,
            options.ParticipantIdGain,
            options.BuiltinUnicastPortOffset,
            domainId,
            options.TargetParticipantIndexStart);
        var unicastEnd = DiscoveryOptions.BuiltinUnicastPort(
            options.BasePort,
            options.DomainIdGain,
            options.ParticipantIdGain,
            options.BuiltinUnicastPortOffset,
            domainId,
            options.TargetParticipantIndexEnd);
        var unicastCount = Math.Max(0, options.TargetParticipantIndexEnd - options.TargetParticipantIndexStart + 1);
        return new DomainListenPortSummary(
            domainId,
            multicast,
            listenUnicast,
            Math.Min(unicastStart, unicastEnd),
            Math.Max(unicastStart, unicastEnd),
            unicastCount,
            1 + (multicast.HasValue ? 1 : 0));
    }
}
