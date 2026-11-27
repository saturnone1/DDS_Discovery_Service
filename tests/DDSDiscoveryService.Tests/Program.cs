using System.Net;
using DDSDiscoveryService;

namespace DDSDiscoveryService.Tests;

internal static class Program
{
    public static void Main()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("RTPS magic is detected", RtpsMagicIsDetected),
            ("Non-RTPS datagram is rejected", NonRtpsDatagramIsRejected),
            ("Domain port is calculated", DomainPortIsCalculated),
            ("Domain parser supports all wildcard", DomainParserSupportsAllWildcard),
            ("Default all-domain listen ports are bounded", DefaultAllDomainListenPortsAreBounded),
            ("Builtin unicast fanout ports are calculated", BuiltinUnicastFanoutPortsAreCalculated),
            ("New endpoint receives cached announcements in same domain", NewEndpointReceivesCachedAnnouncements),
            ("Registry separates domains", RegistrySeparatesDomains),
            ("Snapshot excludes source endpoint", SnapshotExcludesSourceEndpoint),
            ("Expired endpoints are removed", ExpiredEndpointsAreRemoved),
            ("Gossip merge prefers newer state", GossipMergePrefersNewerState),
            ("Max endpoint guard is disabled by default", MaxEndpointGuardIsDisabledByDefault),
            ("Gossip snapshot includes cached datagram hashes", GossipSnapshotIncludesCachedDatagramHashes),
            ("Backpressure is tracked by domain", BackpressureIsTrackedByDomain),
            ("Recent outbound datagrams suppress immediate loopback", RecentOutboundDatagramsSuppressImmediateLoopback),
            ("Recent backpressure makes readiness fail temporarily", RecentBackpressureMakesReadinessFailTemporarily),
            ("Debug snapshot can target one domain", DebugSnapshotCanTargetOneDomain),
        };

        foreach (var test in tests)
        {
            test.Run();
            Console.WriteLine($"PASS {test.Name}");
        }
    }

    private static void RtpsMagicIsDetected()
    {
        Assert(RtpsPacket.HasRtpsMagic("RTPS"u8.ToArray()));
    }

    private static void NonRtpsDatagramIsRejected()
    {
        Assert(!RtpsPacket.HasRtpsMagic("NOPE"u8.ToArray()));
    }

    private static void DomainPortIsCalculated()
    {
        Assert(DiscoveryOptions.BuiltinMulticastPort(7400, 250, 0, 0) == 7400);
        Assert(DiscoveryOptions.BuiltinMulticastPort(7400, 250, 1, 0) == 7650);
        Assert(DiscoveryOptions.BuiltinUnicastPort(7400, 250, 2, 10, 0, 0) == 7410);
        Assert(DiscoveryOptions.BuiltinUnicastPort(7400, 250, 2, 10, 0, 32) == 7474);
        Assert(DiscoveryOptions.BuiltinUnicastPort(7400, 250, 2, 10, 1, 0) == 7660);
    }

    private static void BuiltinUnicastFanoutPortsAreCalculated()
    {
        var options = CreateOptions();
        var ports = options.BuiltinUnicastPorts(0);

        Assert(ports.Count == 33);
        Assert(ports[0] == 7410);
        Assert(ports[^1] == 7474);
    }

    private static void DefaultAllDomainListenPortsAreBounded()
    {
        var options = CreateOptions(domains: DiscoveryOptions.AllConnextDomains());

        Assert(options.ListenPorts.Count == 466);
        Assert(options.ListenPorts.Count(port => port.Kind == "builtin-unicast") == 233);
        Assert(options.ListenPorts.Count(port => port.Kind == "builtin-multicast") == 233);
        Assert(options.ServiceUnicastPort(1) == 7660);
    }

    private static void DomainParserSupportsAllWildcard()
    {
        var all = DiscoveryOptions.AllConnextDomains();
        Assert(all.Count == 233);
        Assert(all[0] == 0);
        Assert(all[^1] == 232);
        Assert(DiscoveryOptions.FormatDomains(all) == "0-232");
    }

    private static void NewEndpointReceivesCachedAnnouncements()
    {
        var registry = CreateRegistry();
        var first = Endpoint("10.0.0.1", 7400);
        var second = Endpoint("10.0.0.2", 7400);
        var firstPayload = "RTPS-first"u8.ToArray();
        var secondPayload = "RTPS-second"u8.ToArray();

        var firstResult = registry.UpsertLocal(0, first, firstPayload, DateTimeOffset.UtcNow);
        var secondResult = registry.UpsertLocal(0, second, secondPayload, DateTimeOffset.UtcNow);

        Assert(firstResult.IsNewEndpoint);
        Assert(firstResult.ReplayDatagrams.Count == 0);
        Assert(secondResult.IsNewEndpoint);
        Assert(secondResult.ReplayDatagrams.Count == 1);
        Assert(secondResult.ReplayDatagrams[0].SequenceEqual(firstPayload));
    }

    private static void RegistrySeparatesDomains()
    {
        var registry = CreateRegistry();
        var first = Endpoint("10.0.0.1", 7400);
        var second = Endpoint("10.0.0.2", 7650);
        registry.UpsertLocal(0, first, "RTPS-domain0"u8.ToArray(), DateTimeOffset.UtcNow);

        var result = registry.UpsertLocal(1, second, "RTPS-domain1"u8.ToArray(), DateTimeOffset.UtcNow);

        Assert(result.ReplayDatagrams.Count == 0);
    }

    private static void SnapshotExcludesSourceEndpoint()
    {
        var registry = CreateRegistry();
        var first = Endpoint("10.0.0.1", 7400);
        var second = Endpoint("10.0.0.2", 7400);
        var now = DateTimeOffset.UtcNow;
        registry.UpsertLocal(0, first, "RTPS-first"u8.ToArray(), now);
        registry.UpsertLocal(0, second, "RTPS-second"u8.ToArray(), now);

        var targets = registry.SnapshotTargetsExcept(0, first, now);

        Assert(targets.Count == 1);
        Assert(targets[0].Equals(second));
    }

    private static void ExpiredEndpointsAreRemoved()
    {
        var registry = CreateRegistry();
        var endpoint = Endpoint("10.0.0.1", 7400);
        var now = DateTimeOffset.UtcNow;
        registry.UpsertLocal(0, endpoint, "RTPS-first"u8.ToArray(), now);

        var removed = registry.RemoveExpired(now.AddSeconds(31));

        Assert(removed == 1);
        Assert(registry.Count == 0);
    }

    private static void GossipMergePrefersNewerState()
    {
        var registry = CreateRegistry();
        var endpoint = Endpoint("10.0.0.1", 7400);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var older = new GossipSnapshot(
            "node-a",
            now,
            [new GossipEndpoint(0, endpoint.Address.ToString(), endpoint.Port, now, now, 1, ["RTPS-old"u8.ToArray()], [])]);
        var newer = new GossipSnapshot(
            "node-a",
            now + 1,
            [new GossipEndpoint(0, endpoint.Address.ToString(), endpoint.Port, now + 1, now + 1, 2, ["RTPS-new"u8.ToArray()], [])]);

        Assert(registry.MergeSnapshot(newer, DateTimeOffset.UtcNow).ChangedEndpoints == 1);
        Assert(registry.MergeSnapshot(older, DateTimeOffset.UtcNow).ChangedEndpoints == 0);
    }

    private static void MaxEndpointGuardIsDisabledByDefault()
    {
        var options = CreateOptions(maxEndpointsPerDomain: 0);
        var registry = new EndpointRegistry(options);
        var now = DateTimeOffset.UtcNow;

        registry.UpsertLocal(0, Endpoint("10.0.0.1", 7400), "RTPS-a"u8.ToArray(), now);
        registry.UpsertLocal(0, Endpoint("10.0.0.2", 7400), "RTPS-b"u8.ToArray(), now);

        Assert(registry.Count == 2);
    }

    private static void GossipSnapshotIncludesCachedDatagramHashes()
    {
        var registry = CreateRegistry();
        var now = DateTimeOffset.UtcNow;
        registry.UpsertLocal(0, Endpoint("10.0.0.1", 7400), "RTPS-a"u8.ToArray(), now);

        var snapshot = registry.SnapshotForGossip("node-a", now);

        Assert(snapshot.Endpoints.Count == 1);
        Assert(snapshot.Endpoints[0].Datagrams.Count == 1);
        Assert(snapshot.Endpoints[0].DatagramHashes.Count == 1);
        Assert(!string.IsNullOrWhiteSpace(snapshot.Endpoints[0].DatagramHashes[0]));
    }

    private static void BackpressureIsTrackedByDomain()
    {
        var health = new HealthState();

        health.IncrementBackpressure(0);
        health.IncrementBackpressure(2);
        health.IncrementBackpressure(2);
        var snapshot = health.Snapshot();

        Assert(snapshot.BackpressureCount == 3);
        Assert(snapshot.BackpressureByDomain[0] == 1);
        Assert(snapshot.BackpressureByDomain[2] == 2);
    }

    private static void RecentOutboundDatagramsSuppressImmediateLoopback()
    {
        var history = new RecentOutboundDatagrams(TimeSpan.FromSeconds(1), capacity: 4);
        var now = DateTimeOffset.UtcNow;
        var payload = "RTPS-loop"u8.ToArray();

        history.Record(0, payload, now);

        Assert(history.WasRecentlySent(0, payload, now.AddMilliseconds(100)));
        Assert(!history.WasRecentlySent(1, payload, now.AddMilliseconds(100)));
        Assert(!history.WasRecentlySent(0, payload, now.AddSeconds(2)));
    }

    private static void RecentBackpressureMakesReadinessFailTemporarily()
    {
        var health = new HealthState();
        var now = DateTimeOffset.UtcNow;
        health.MarkListenersStarted();
        health.MarkRelayTick(now);
        health.IncrementBackpressure(0, now);
        var snapshot = health.Snapshot();

        Assert(!DDSDiscoveryService.Monitoring.DiscoveryMonitorService.IsReady(snapshot, now));
        var recoveredAt = now.AddSeconds(31);
        health.MarkRelayTick(recoveredAt);
        Assert(DDSDiscoveryService.Monitoring.DiscoveryMonitorService.IsReady(health.Snapshot(), recoveredAt));
    }

    private static void DebugSnapshotCanTargetOneDomain()
    {
        var registry = CreateRegistry();
        var now = DateTimeOffset.UtcNow;
        registry.UpsertLocal(0, Endpoint("10.0.0.1", 7410), "RTPS-domain0"u8.ToArray(), now);
        registry.UpsertLocal(1, Endpoint("10.0.0.2", 7660), "RTPS-domain1"u8.ToArray(), now);

        var domainZero = registry.SnapshotDebugDomain(now, 0);
        var missingDomain = registry.SnapshotDebugDomain(now, 99);

        Assert(domainZero.Endpoints.Count == 1);
        Assert(domainZero.Endpoints[0].DomainId == 0);
        Assert(missingDomain.Endpoints.Count == 0);
    }

    private static EndpointRegistry CreateRegistry()
        => new(CreateOptions());

    private static DiscoveryOptions CreateOptions(int maxEndpointsPerDomain = 0, IReadOnlyList<int>? domains = null)
        => new(
            IPAddress.Any,
            7400,
            domains ?? [0],
            250,
            2,
            0,
            10,
            0,
            0,
            32,
            true,
            IPAddress.Parse("239.255.0.1"),
            TimeSpan.FromSeconds(30),
            1,
            maxEndpointsPerDomain,
            65535,
            8192,
            2,
            4 * 1024 * 1024,
            1024 * 1024,
            8080,
            "dds-discovery-peer.default.svc.cluster.local",
            true,
            "test-node",
            null,
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(10),
            false);

    private static IPEndPoint Endpoint(string address, int port)
        => new(IPAddress.Parse(address), port);

    private static void Assert(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Assertion failed");
    }
}
