# DDS Discovery Service

[한국어](README.ko.md) · **English**

> Active-active RTPS/SPDP relay that lets RTI Connext DDS participants discover each other in Kubernetes networks where multicast discovery is unavailable or unreliable.

![.NET](https://img.shields.io/badge/.NET-9-512BD4)
![RTI Connext DDS](https://img.shields.io/badge/target-RTI%20Connext%20DDS-0F6CBD)
![Kubernetes](https://img.shields.io/badge/deploy-Kubernetes%20StatefulSet-326CE5)

This is **not** RTI Cloud Discovery Service and not a full DDS discovery-server implementation. It does not modify RTPS packets, rewrite locators, traverse NAT or implement RTPS Security. It is a rendezvous point that participants reach through `initial_peers`; data traffic stays peer-to-peer.

## Features

- Accepts UDP datagrams starting with `RTPS`, infers the domain from the local port, replays cached announcements to new endpoints and forwards discovery datagrams to all known endpoints except the sender.
- Follows the RTI well-known port model, supports domains `0-232` by default and fans out to participant indexes `0-32`.
- Three-replica StatefulSet by default; replicas exchange endpoint snapshots over `/gossip` through a headless peer service.
- Bounded send queue with backpressure, TTL-based endpoint expiry, configurable socket buffers and send workers.
- Health, metrics and a summary-first Blazor operator UI; cached RTPS payloads are never exposed.

## Architecture

```mermaid
flowchart LR
  p1[RTI participant A] -- "SPDP via initial_peers" --> r0[dds-discovery-0]
  p2[RTI participant B] -- "SPDP via initial_peers" --> r1[dds-discovery-1]
  r0 <-- "/gossip endpoint snapshots" --> r1
  r1 <--> r2[dds-discovery-2]
  r0 -- "replay + forward" --> p2
  r1 -- "replay + forward" --> p1
  p1 <-. "data: peer to peer" .-> p2
```

## Quick start

```powershell
dotnet build .\DDSDiscoveryService.sln
dotnet run --project .\tests\DDSDiscoveryService.Tests\DDSDiscoveryService.Tests.csproj
docker build -t dds-discovery:test -f .\Dockerfile .
kubectl apply -f .\k8s\dds-discovery.yaml
```

Point RTI Connext participants at the headless service (the domain ID is not part of the locator):

```text
[0]@builtin.udpv4://dds-discovery.default.svc.cluster.local
```

The manifest creates `dds-discovery` (client-facing headless DNS), `dds-discovery-peer` (headless gossip channel) and `dds-discovery-ui` (LoadBalancer for the operator UI and diagnostics). Keep NetworkPolicy and firewall rules aligned with the RTI well-known ports of the domains you enable. Participants that rely only on multicast do not use the relay; if the CNI forwards multicast they can still find each other directly.

For a standalone local container set `DDS_DISCOVERY_GOSSIP_ENABLED=false` so it does not keep resolving the Kubernetes peer service.

### Endpoints

`GET /health/live`, `/health/ready`, `/metrics`, `/debug/endpoints`, `POST /gossip`; operator UI `GET /ui`, `GET /api/status`, `GET /api/endpoints?domain=0`.

### Main settings (environment)

| Variable | Default |
|---|---|
| `DDS_DISCOVERY_BASE_PORT` / `DOMAIN_ID_GAIN` / `PARTICIPANT_ID_GAIN` | `7400` / `250` / `2` |
| `DDS_DISCOVERY_DOMAINS` | `all` |
| `DDS_DISCOVERY_ENDPOINT_TTL_SECONDS` | `30` |
| `DDS_DISCOVERY_OUTBOUND_QUEUE_CAPACITY` / `SEND_WORKER_COUNT` | `8192` / `2` |
| `DDS_DISCOVERY_MULTICAST_OBSERVER_ENABLED` / `MULTICAST_ADDRESS` | `true` / `239.255.0.1` |
| `DDS_DISCOVERY_GOSSIP_ENABLED` / `GOSSIP_INTERVAL_SECONDS` | `true` / `2` |
| `DDS_DISCOVERY_PEER_SERVICE_DNS` | `dds-discovery-peer.default.svc.cluster.local` |

`DDS_DISCOVERY_MAX_ENDPOINTS_PER_DOMAIN=0` disables hard eviction (TTL only). The full list is in the source of `src/DDSDiscoveryService`.

## Integration smoke test

`k8s/asap-dds-discovery-smoke.yaml` and `k8s/asap-dds-multicast-smoke.yaml` are test-only compositions that deploy one discovery pod and two workbench pods wired through `initial_peers`.

## Requirements

.NET 9 SDK, Docker, a Kubernetes cluster; RTI Connext DDS participants as clients.

## License

No license file is present in this repository, so all rights are reserved by the owner by default. Design references: RTI Cloud Discovery Service, Fast DDS Discovery Server and OpenDDS RtpsRelay documentation (not used as code).
