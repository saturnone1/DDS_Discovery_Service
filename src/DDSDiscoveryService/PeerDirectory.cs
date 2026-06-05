using System.Net;
using Microsoft.Extensions.Logging;

namespace DDSDiscoveryService;

public sealed class PeerDirectory
{
    private readonly DiscoveryOptions _options;
    private readonly ILogger<PeerDirectory> _logger;
    private readonly object _gate = new();
    private IReadOnlyList<Uri> _peers = [];
    private DateTimeOffset _lastResolve = DateTimeOffset.MinValue;
    private DateTimeOffset _lastResolveFailureLog = DateTimeOffset.MinValue;

    public PeerDirectory(DiscoveryOptions options, ILogger<PeerDirectory> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<IReadOnlyList<Uri>> GetPeersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (now - _lastResolve < _options.PeerResolveInterval)
                return _peers;
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(_options.PeerServiceDns, cancellationToken);
            var peers = addresses
                .Where(address => _options.PodIp is null || !address.Equals(_options.PodIp))
                .Distinct()
                .Select(address => new Uri($"http://{FormatAddress(address)}:{_options.PeerPort}"))
                .ToArray();

            lock (_gate)
            {
                _peers = peers;
                _lastResolve = now;
            }

            return peers;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_gate)
            {
                if (now - _lastResolveFailureLog > TimeSpan.FromMinutes(5))
                {
                    _lastResolveFailureLog = now;
                    _logger.LogWarning(ex, "DDS discovery peer DNS resolve failed dns={Dns}", _options.PeerServiceDns);
                }
                else
                {
                    _logger.LogDebug(ex, "DDS discovery peer DNS resolve failed dns={Dns}", _options.PeerServiceDns);
                }

                _lastResolve = now;
                return _peers;
            }
        }
    }

    private static string FormatAddress(IPAddress address)
        => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{address}]"
            : address.ToString();
}
