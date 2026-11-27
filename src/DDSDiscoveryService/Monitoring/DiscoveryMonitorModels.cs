namespace DDSDiscoveryService.Monitoring;

public sealed record DiscoveryMonitorSnapshot(
    long NowUnixMs,
    bool Ready,
    HealthSnapshot Health,
    IReadOnlyList<DomainMonitorStats> Domains,
    DiscoveryOptionsSummary Options);

public sealed record DomainMonitorStats(
    int DomainId,
    int EndpointCount,
    long PacketCount,
    long LastPacketUnixMs,
    long LastPacketAgeMs,
    long BackpressureCount,
    DomainListenPortSummary Ports);

public sealed record DomainListenPortSummary(
    int DomainId,
    int? BuiltinMulticastPort,
    int ServiceUnicastPort,
    int TargetUnicastStartPort,
    int TargetUnicastEndPort,
    int TargetUnicastPortCount,
    int ListenPortCount);

public sealed record DiscoveryOptionsSummary(
    string BindAddress,
    int PeerPort,
    string PeerServiceDns,
    bool GossipEnabled,
    string PodName,
    string? PodIp,
    IReadOnlyList<int> Domains,
    int BasePort,
    int DomainIdGain,
    int ParticipantIdGain,
    int BuiltinMulticastPortOffset,
    int BuiltinUnicastPortOffset,
    int ServiceParticipantIndex,
    int TargetParticipantIndexStart,
    int TargetParticipantIndexEnd,
    bool MulticastObserverEnabled,
    string MulticastAddress,
    int ListenPortCount,
    int EndpointTtlSeconds,
    int ReplayCachePerEndpoint,
    int MaxEndpointsPerDomain,
    int MaxDatagramBytes,
    int OutboundQueueCapacity,
    int SendWorkerCount,
    int SocketReceiveBufferBytes,
    int SocketSendBufferBytes,
    int GossipIntervalSeconds,
    int PeerResolveIntervalSeconds,
    bool LogPackets,
    IReadOnlyList<DomainListenPortSummary> ListenPorts);

public sealed record MonitorEndpointSnapshot(
    long CreatedUnixMs,
    int? DomainFilter,
    IReadOnlyList<RegistryDebugEndpoint> Endpoints);
