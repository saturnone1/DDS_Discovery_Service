using System.Net;

namespace DDSDiscoveryService;

public sealed record DiscoveryOptions(
    IPAddress BindAddress,
    int BasePort,
    IReadOnlyList<int> Domains,
    int DomainIdGain,
    int ParticipantIdGain,
    int BuiltinMulticastPortOffset,
    int BuiltinUnicastPortOffset,
    int ServiceParticipantIndex,
    int TargetParticipantIndexStart,
    int TargetParticipantIndexEnd,
    bool MulticastObserverEnabled,
    IPAddress MulticastAddress,
    TimeSpan EndpointTtl,
    int ReplayCachePerEndpoint,
    int MaxEndpointsPerDomain,
    int MaxDatagramBytes,
    int OutboundQueueCapacity,
    int SendWorkerCount,
    int SocketReceiveBufferBytes,
    int SocketSendBufferBytes,
    int PeerPort,
    string PeerServiceDns,
    bool GossipEnabled,
    string PodName,
    IPAddress? PodIp,
    TimeSpan GossipInterval,
    TimeSpan PeerResolveInterval,
    bool LogPackets)
{
    public const int MinConnextDomainId = 0;
    public const int MaxConnextDomainId = 232;

    public IReadOnlyList<DiscoveryListenPort> ListenPorts
        => BuildListenPorts().ToArray();

    public string DomainSummary
        => FormatDomains(Domains);

    public IReadOnlyList<int> BuiltinUnicastPorts(int domainId)
        => Enumerable.Range(TargetParticipantIndexStart, TargetParticipantIndexEnd - TargetParticipantIndexStart + 1)
            .Select(participantId => BuiltinUnicastPort(BasePort, DomainIdGain, ParticipantIdGain, BuiltinUnicastPortOffset, domainId, participantId))
            .Distinct()
            .Order()
            .ToArray();

    public int ServiceUnicastPort(int domainId)
        => BuiltinUnicastPort(BasePort, DomainIdGain, ParticipantIdGain, BuiltinUnicastPortOffset, domainId, ServiceParticipantIndex);

    public static int BuiltinMulticastPort(
        int basePort,
        int domainIdGain,
        int domainId,
        int builtinMulticastPortOffset)
        => basePort + (domainIdGain * domainId) + builtinMulticastPortOffset;

    public static int BuiltinUnicastPort(
        int basePort,
        int domainIdGain,
        int participantIdGain,
        int builtinUnicastPortOffset,
        int domainId,
        int participantId)
        => basePort + (domainIdGain * domainId) + (participantIdGain * participantId) + builtinUnicastPortOffset;

    private IEnumerable<DiscoveryListenPort> BuildListenPorts()
    {
        foreach (var domainId in Domains.Distinct().Order())
        {
            if (MulticastObserverEnabled)
            {
                yield return new DiscoveryListenPort(
                    domainId,
                    null,
                    BuiltinMulticastPort(BasePort, DomainIdGain, domainId, BuiltinMulticastPortOffset),
                    "builtin-multicast");
            }

            yield return new DiscoveryListenPort(
                domainId,
                ServiceParticipantIndex,
                ServiceUnicastPort(domainId),
                "builtin-unicast");
        }
    }

    public static DiscoveryOptions FromEnvironment()
    {
        var bind = Environment.GetEnvironmentVariable("DDS_DISCOVERY_BIND_ADDRESS");
        var basePort = Environment.GetEnvironmentVariable("DDS_DISCOVERY_BASE_PORT")
            ?? Environment.GetEnvironmentVariable("DDS_DISCOVERY_PORT");
        var domains = Environment.GetEnvironmentVariable("DDS_DISCOVERY_DOMAINS");
        var domainIdGain = Environment.GetEnvironmentVariable("DDS_DISCOVERY_DOMAIN_ID_GAIN");
        var participantIdGain = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PARTICIPANT_ID_GAIN");
        var builtinMulticastOffset = Environment.GetEnvironmentVariable("DDS_DISCOVERY_BUILTIN_MULTICAST_PORT_OFFSET");
        var builtinUnicastOffset = Environment.GetEnvironmentVariable("DDS_DISCOVERY_BUILTIN_UNICAST_PORT_OFFSET");
        var serviceParticipantIndex = Environment.GetEnvironmentVariable("DDS_DISCOVERY_SERVICE_PARTICIPANT_INDEX");
        var legacyParticipantStart = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PARTICIPANT_INDEX_START");
        var legacyParticipantEnd = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PARTICIPANT_INDEX_END");
        var targetParticipantStart = Environment.GetEnvironmentVariable("DDS_DISCOVERY_TARGET_PARTICIPANT_INDEX_START")
            ?? legacyParticipantStart;
        var targetParticipantEnd = Environment.GetEnvironmentVariable("DDS_DISCOVERY_TARGET_PARTICIPANT_INDEX_END")
            ?? legacyParticipantEnd;
        var multicastObserver = Environment.GetEnvironmentVariable("DDS_DISCOVERY_MULTICAST_OBSERVER_ENABLED")
            ?? Environment.GetEnvironmentVariable("DDS_DISCOVERY_INCLUDE_BUILTIN_MULTICAST_PORT");
        var multicastAddress = Environment.GetEnvironmentVariable("DDS_DISCOVERY_MULTICAST_ADDRESS");
        var ttl = Environment.GetEnvironmentVariable("DDS_DISCOVERY_ENDPOINT_TTL_SECONDS");
        var replay = Environment.GetEnvironmentVariable("DDS_DISCOVERY_REPLAY_CACHE_PER_ENDPOINT");
        var maxEndpoints = Environment.GetEnvironmentVariable("DDS_DISCOVERY_MAX_ENDPOINTS_PER_DOMAIN")
            ?? Environment.GetEnvironmentVariable("DDS_DISCOVERY_MAX_ENDPOINTS");
        var maxDatagramBytes = Environment.GetEnvironmentVariable("DDS_DISCOVERY_MAX_DATAGRAM_BYTES");
        var outboundQueueCapacity = Environment.GetEnvironmentVariable("DDS_DISCOVERY_OUTBOUND_QUEUE_CAPACITY");
        var sendWorkerCount = Environment.GetEnvironmentVariable("DDS_DISCOVERY_SEND_WORKER_COUNT");
        var receiveBuffer = Environment.GetEnvironmentVariable("DDS_DISCOVERY_SOCKET_RECEIVE_BUFFER_BYTES");
        var sendBuffer = Environment.GetEnvironmentVariable("DDS_DISCOVERY_SOCKET_SEND_BUFFER_BYTES");
        var peerPort = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PEER_PORT");
        var peerServiceDns = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PEER_SERVICE_DNS");
        var gossipEnabled = Environment.GetEnvironmentVariable("DDS_DISCOVERY_GOSSIP_ENABLED");
        var podName = Environment.GetEnvironmentVariable("POD_NAME")
            ?? Environment.GetEnvironmentVariable("HOSTNAME");
        var podIp = Environment.GetEnvironmentVariable("POD_IP");
        var gossipInterval = Environment.GetEnvironmentVariable("DDS_DISCOVERY_GOSSIP_INTERVAL_SECONDS");
        var peerResolveInterval = Environment.GetEnvironmentVariable("DDS_DISCOVERY_PEER_RESOLVE_INTERVAL_SECONDS");
        var logPackets = Environment.GetEnvironmentVariable("DDS_DISCOVERY_LOG_PACKETS");

        return new DiscoveryOptions(
            IPAddress.TryParse(bind, out var address) ? address : IPAddress.Any,
            int.TryParse(basePort, out var p) && p > 0 ? p : 7400,
            ParseDomains(domains),
            int.TryParse(domainIdGain, out var dig) && dig > 0 ? dig : 250,
            int.TryParse(participantIdGain, out var pig) && pig > 0 ? pig : 2,
            int.TryParse(builtinMulticastOffset, out var bmo) && bmo >= 0 ? bmo : 0,
            int.TryParse(builtinUnicastOffset, out var buo) && buo >= 0 ? buo : 10,
            int.TryParse(serviceParticipantIndex, out var spi) && spi >= 0 ? spi : 0,
            int.TryParse(targetParticipantStart, out var tps) && tps >= 0 ? tps : 0,
            Math.Max(
                int.TryParse(targetParticipantStart, out var tpsForEnd) && tpsForEnd >= 0 ? tpsForEnd : 0,
                int.TryParse(targetParticipantEnd, out var tpe) && tpe >= 0 ? tpe : 32),
            bool.TryParse(multicastObserver, out var mo) ? mo : true,
            IPAddress.TryParse(multicastAddress, out var ma) ? ma : IPAddress.Parse("239.255.0.1"),
            TimeSpan.FromSeconds(int.TryParse(ttl, out var t) && t > 0 ? t : 30),
            int.TryParse(replay, out var r) && r > 0 ? r : 1,
            int.TryParse(maxEndpoints, out var me) && me > 0 ? me : 0,
            int.TryParse(maxDatagramBytes, out var md) && md > 0 ? md : 65535,
            int.TryParse(outboundQueueCapacity, out var oq) && oq > 0 ? oq : 8192,
            int.TryParse(sendWorkerCount, out var sw) && sw > 0 ? sw : 2,
            int.TryParse(receiveBuffer, out var rb) && rb > 0 ? rb : 4 * 1024 * 1024,
            int.TryParse(sendBuffer, out var sb) && sb > 0 ? sb : 1024 * 1024,
            int.TryParse(peerPort, out var pp) && pp > 0 ? pp : 8080,
            string.IsNullOrWhiteSpace(peerServiceDns) ? "dds-discovery-peer.default.svc.cluster.local" : peerServiceDns,
            !bool.TryParse(gossipEnabled, out var ge) || ge,
            string.IsNullOrWhiteSpace(podName) ? Environment.MachineName : podName,
            IPAddress.TryParse(podIp, out var pi) ? pi : null,
            TimeSpan.FromSeconds(int.TryParse(gossipInterval, out var gi) && gi > 0 ? gi : 2),
            TimeSpan.FromSeconds(int.TryParse(peerResolveInterval, out var pri) && pri > 0 ? pri : 10),
            bool.TryParse(logPackets, out var lp) && lp);
    }

    private static IReadOnlyList<int> ParseDomains(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return AllConnextDomains();

        var normalized = value.Trim();
        if (normalized.Equals("*", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("all", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("any", StringComparison.OrdinalIgnoreCase))
        {
            return AllConnextDomains();
        }

        return value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(ParseDomainToken)
            .Where(domain => domain is >= MinConnextDomainId and <= MaxConnextDomainId)
            .Distinct()
            .Order()
            .ToArray();
    }

    public static IReadOnlyList<int> AllConnextDomains()
        => Enumerable.Range(MinConnextDomainId, MaxConnextDomainId - MinConnextDomainId + 1).ToArray();

    public static string FormatDomains(IReadOnlyList<int> domains)
    {
        var ordered = domains.Distinct().Order().ToArray();
        if (ordered.Length == 0)
            return "none";

        var ranges = new List<string>();
        var start = ordered[0];
        var previous = ordered[0];

        for (var i = 1; i < ordered.Length; i++)
        {
            var current = ordered[i];
            if (current == previous + 1)
            {
                previous = current;
                continue;
            }

            ranges.Add(FormatRange(start, previous));
            start = previous = current;
        }

        ranges.Add(FormatRange(start, previous));
        return string.Join(",", ranges);
    }

    private static IEnumerable<int> ParseDomainToken(string token)
    {
        var parts = token.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2
            && int.TryParse(parts[0], out var start)
            && int.TryParse(parts[1], out var end)
            && start <= end)
        {
            return Enumerable.Range(start, end - start + 1);
        }

        return int.TryParse(token, out var domain) ? [domain] : [];
    }

    private static string FormatRange(int start, int end)
        => start == end ? start.ToString() : $"{start}-{end}";
}

public sealed record DiscoveryListenPort(int DomainId, int? ParticipantId, int Port, string Kind);
