using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DDSDiscoveryService;

public sealed class UdpDiscoveryRelay : BackgroundService
{
    private readonly DiscoveryOptions _options;
    private readonly EndpointRegistry _registry;
    private readonly HealthState _health;
    private readonly ILogger<UdpDiscoveryRelay> _logger;
    private readonly RecentOutboundDatagrams _recentOutbound = new();

    public UdpDiscoveryRelay(
        DiscoveryOptions options,
        EndpointRegistry registry,
        HealthState health,
        ILogger<UdpDiscoveryRelay> logger)
    {
        _options = options;
        _registry = registry;
        _health = health;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var cleanupTimer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        var outbound = Channel.CreateBounded<OutboundDatagram>(new BoundedChannelOptions(_options.OutboundQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });

        var sockets = _options.ListenPorts
            .Select(CreateSocket)
            .ToArray();

        _health.MarkListenersStarted();
        _logger.LogInformation(
            "DDS discovery relay listening domains={Domains} ports={Ports} basePort={BasePort} serviceIndex={ServiceIndex} targetIndexes={TargetStart}-{TargetEnd} multicastObserver={MulticastObserver} ttl={TtlSeconds}s maxEndpointsPerDomain={MaxEndpoints}",
            _options.DomainSummary,
            sockets.Length,
            _options.BasePort,
            _options.ServiceParticipantIndex,
            _options.TargetParticipantIndexStart,
            _options.TargetParticipantIndexEnd,
            _options.MulticastObserverEnabled,
            _options.EndpointTtl.TotalSeconds,
            _options.MaxEndpointsPerDomain == 0 ? "unlimited" : _options.MaxEndpointsPerDomain.ToString());

        var receiveTasks = sockets
            .Select(socket => ReceiveLoopAsync(socket.DomainId, socket.Port, socket.Udp, outbound.Writer, stoppingToken))
            .ToArray();
        var sendTasks = Enumerable.Range(0, _options.SendWorkerCount)
            .Select(_ => SendLoopAsync(outbound.Reader, sockets, stoppingToken))
            .ToArray();
        var cleanupTask = CleanupLoopAsync(cleanupTimer, stoppingToken);

        try
        {
            await Task.WhenAll(receiveTasks.Concat(sendTasks).Append(cleanupTask));
        }
        finally
        {
            outbound.Writer.TryComplete();
            foreach (var socket in sockets)
                socket.Udp.Dispose();
        }
    }

    private DomainSocket CreateSocket(DiscoveryListenPort listenPort)
    {
        var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(_options.BindAddress, listenPort.Port));
        udp.Client.ReceiveBufferSize = _options.SocketReceiveBufferBytes;
        udp.Client.SendBufferSize = _options.SocketSendBufferBytes;
        if (listenPort.Kind == "builtin-multicast")
            udp.JoinMulticastGroup(_options.MulticastAddress);
        return new DomainSocket(listenPort.DomainId, listenPort.Port, udp);
    }

    private async Task ReceiveLoopAsync(
        int domainId,
        int localPort,
        UdpClient udp,
        ChannelWriter<OutboundDatagram> outbound,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(cancellationToken);
                _health.MarkRelayTick(DateTimeOffset.UtcNow);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DDS discovery receive failed domain={DomainId} localPort={LocalPort}; continuing", domainId, localPort);
                continue;
            }

            if (result.Buffer.Length > _options.MaxDatagramBytes)
            {
                _logger.LogWarning(
                    "Ignoring oversized DDS discovery datagram domain={DomainId} from {Endpoint} bytes={Bytes} max={Max}",
                    domainId,
                    result.RemoteEndPoint,
                    result.Buffer.Length,
                    _options.MaxDatagramBytes);
                continue;
            }

            if (!RtpsPacket.HasRtpsMagic(result.Buffer))
            {
                if (_options.LogPackets)
                    _logger.LogInformation("Ignoring non-RTPS datagram domain={DomainId} localPort={LocalPort} from {Endpoint} bytes={Bytes}", domainId, localPort, result.RemoteEndPoint, result.Buffer.Length);
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            if (_recentOutbound.WasRecentlySent(domainId, result.Buffer, now))
            {
                _health.IncrementLoopbackDrop(domainId);
                continue;
            }

            var upsert = _registry.UpsertLocal(domainId, result.RemoteEndPoint, result.Buffer, now);

            if (_options.LogPackets)
            {
                _logger.LogInformation(
                    "RTPS discovery datagram domain={DomainId} localPort={LocalPort} from {Endpoint} bytes={Bytes} new={IsNew} endpoints={Count}",
                    domainId,
                    localPort,
                    result.RemoteEndPoint,
                    result.Buffer.Length,
                    upsert.IsNewEndpoint,
                    _registry.Count);
            }

            if (upsert.IsNewEndpoint)
                await EnqueueCachedAnnouncementsAsync(domainId, outbound, result.RemoteEndPoint, upsert.ReplayDatagrams, cancellationToken);

            await EnqueueForKnownPeersAsync(domainId, outbound, result.RemoteEndPoint, result.Buffer, now, cancellationToken);
        }
    }

    private async Task EnqueueCachedAnnouncementsAsync(
        int domainId,
        ChannelWriter<OutboundDatagram> outbound,
        IPEndPoint target,
        IReadOnlyList<byte[]> datagrams,
        CancellationToken cancellationToken)
    {
        foreach (var datagram in datagrams)
            await WriteOutboundAsync(outbound, new OutboundDatagram(domainId, target, datagram, "replay"), cancellationToken);
    }

    private async Task EnqueueForKnownPeersAsync(
        int domainId,
        ChannelWriter<OutboundDatagram> outbound,
        IPEndPoint source,
        byte[] datagram,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var target in _registry.SnapshotTargetsExcept(domainId, source, now))
            await WriteOutboundAsync(outbound, new OutboundDatagram(domainId, target, datagram, "forward"), cancellationToken);
    }

    private async Task WriteOutboundAsync(
        ChannelWriter<OutboundDatagram> outbound,
        OutboundDatagram datagram,
        CancellationToken cancellationToken)
    {
        foreach (var target in ExpandParticipantTargets(datagram.DomainId, datagram.Target))
        {
            var expanded = datagram with { Target = target };
            if (!outbound.TryWrite(expanded))
            {
                _health.IncrementBackpressure(expanded.DomainId);
                await outbound.WriteAsync(expanded, cancellationToken);
            }
        }
    }

    private IEnumerable<IPEndPoint> ExpandParticipantTargets(int domainId, IPEndPoint observedEndpoint)
    {
        foreach (var port in _options.BuiltinUnicastPorts(domainId))
            yield return new IPEndPoint(observedEndpoint.Address, port);
    }

    private async Task SendLoopAsync(
        ChannelReader<OutboundDatagram> outbound,
        IReadOnlyList<DomainSocket> sockets,
        CancellationToken cancellationToken)
    {
        var socketsByDomain = sockets
            .GroupBy(socket => socket.DomainId)
            .ToDictionary(group => group.Key, group => group.First().Udp);

        try
        {
            await foreach (var item in outbound.ReadAllAsync(cancellationToken))
            {
                if (socketsByDomain.TryGetValue(item.DomainId, out var udp))
                    await TrySendAsync(udp, item.Datagram, item.Target, item.Operation, item.DomainId, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TrySendAsync(
        UdpClient udp,
        byte[] datagram,
        IPEndPoint target,
        string operation,
        int domainId,
        CancellationToken cancellationToken)
    {
        try
        {
            await udp.SendAsync(datagram, target, cancellationToken);
            _recentOutbound.Record(domainId, datagram, DateTimeOffset.UtcNow);
            if (_options.LogPackets)
                _logger.LogInformation("DDS discovery {Operation} sent domain={DomainId} to {Endpoint} bytes={Bytes}", operation, domainId, target, datagram.Length);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _health.IncrementSendFailure();
            _logger.LogWarning(ex, "DDS discovery {Operation} failed domain={DomainId} target={Endpoint} bytes={Bytes}", operation, domainId, target, datagram.Length);
        }
    }

    private async Task CleanupLoopAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                _health.MarkRelayTick(DateTimeOffset.UtcNow);
                var removed = _registry.RemoveExpired(DateTimeOffset.UtcNow);
                if (removed > 0)
                    _logger.LogInformation("DDS discovery expired {Count} endpoint(s); active={Active}", removed, _registry.Count);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed record DomainSocket(int DomainId, int Port, UdpClient Udp);

    private sealed record OutboundDatagram(int DomainId, IPEndPoint Target, byte[] Datagram, string Operation);
}
