using System.Net.Http.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DDSDiscoveryService;

public sealed class GossipSyncService : BackgroundService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly DiscoveryOptions _options;
    private readonly EndpointRegistry _registry;
    private readonly PeerDirectory _peers;
    private readonly HealthState _health;
    private readonly ILogger<GossipSyncService> _logger;

    public GossipSyncService(
        DiscoveryOptions options,
        EndpointRegistry registry,
        PeerDirectory peers,
        HealthState health,
        ILogger<GossipSyncService> logger)
    {
        _options = options;
        _registry = registry;
        _peers = peers;
        _health = health;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.GossipEnabled)
        {
            _logger.LogInformation("DDS discovery gossip is disabled");
            return;
        }

        using var timer = new PeriodicTimer(_options.GossipInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken);

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        _health.MarkGossipAttempt(now);
        var peers = await _peers.GetPeersAsync(now, cancellationToken);
        if (peers.Count == 0)
            return;

        var snapshot = _registry.SnapshotForGossip(_options.PodName, now);
        var success = 0;

        foreach (var peer in peers)
        {
            try
            {
                var response = await Http.PostAsJsonAsync(new Uri(peer, "/gossip"), snapshot, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("DDS discovery gossip failed peer={Peer} status={Status}", peer, response.StatusCode);
                    continue;
                }

                success++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "DDS discovery gossip failed peer={Peer}", peer);
            }
        }

        if (success > 0)
            _health.MarkGossipSuccess(DateTimeOffset.UtcNow);
    }
}
