using DDSDiscoveryService;
using DDSDiscoveryService.Components;
using DDSDiscoveryService.Monitoring;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var options = DiscoveryOptions.FromEnvironment();
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server =>
{
    server.ListenAnyIP(options.PeerPort);
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<EndpointRegistry>();
builder.Services.AddSingleton<HealthState>();
builder.Services.AddSingleton<PeerDirectory>();
builder.Services.AddSingleton<DiscoveryMonitorService>();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHostedService<UdpDiscoveryRelay>();
builder.Services.AddHostedService<GossipSyncService>();

var app = builder.Build();

app.UseStaticFiles();

app.MapGet("/", () => Results.Redirect("/ui"));
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", (HealthState health) =>
{
    var state = health.Snapshot();
    var now = DateTimeOffset.UtcNow;

    return DiscoveryMonitorService.IsReady(state, now)
        ? Results.Ok(new { status = "ready", state })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/metrics", (EndpointRegistry registry, HealthState health) =>
{
    var state = health.Snapshot();
    var lines = new List<string>
    {
        $"""
        dds_discovery_endpoints {registry.Count}
        dds_discovery_send_failures_total {state.SendFailureCount}
        dds_discovery_backpressure_total {state.BackpressureCount}
        dds_discovery_loopback_drops_total {state.LoopbackDropCount}
        """
    };

    foreach (var domain in registry.SnapshotDomainStats(DateTimeOffset.UtcNow))
    {
        lines.Add($"dds_discovery_domain_endpoints{{domain=\"{domain.DomainId}\"}} {domain.EndpointCount}");
        lines.Add($"dds_discovery_domain_packets_total{{domain=\"{domain.DomainId}\"}} {domain.PacketCount}");
        lines.Add($"dds_discovery_domain_last_packet_unix_ms{{domain=\"{domain.DomainId}\"}} {domain.LastPacketUnixMs}");
    }

    foreach (var item in state.BackpressureByDomain.OrderBy(pair => pair.Key))
        lines.Add($"dds_discovery_domain_backpressure_total{{domain=\"{item.Key}\"}} {item.Value}");

    foreach (var item in state.LoopbackDropsByDomain.OrderBy(pair => pair.Key))
        lines.Add($"dds_discovery_domain_loopback_drops_total{{domain=\"{item.Key}\"}} {item.Value}");

    return Results.Text(string.Join(Environment.NewLine, lines), "text/plain");
});

app.MapGet("/debug/endpoints", (EndpointRegistry registry) =>
    Results.Ok(registry.SnapshotDebug(DateTimeOffset.UtcNow)));

app.MapGet("/api/status", (DiscoveryMonitorService monitor) =>
    Results.Ok(monitor.SnapshotStatus(DateTimeOffset.UtcNow)));

app.MapGet("/api/endpoints", (int? domain, DiscoveryMonitorService monitor) =>
    Results.Ok(monitor.SnapshotEndpoints(DateTimeOffset.UtcNow, domain)));

app.MapPost("/gossip", (GossipSnapshot snapshot, EndpointRegistry registry) =>
{
    var result = registry.MergeSnapshot(snapshot, DateTimeOffset.UtcNow);
    return Results.Ok(new { changed = result.ChangedEndpoints });
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .DisableAntiforgery();

await app.RunAsync();
