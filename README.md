# DDS Discovery Service

Active-active RTPS/SPDP relay for RTI Connext DDS participants running in
Kubernetes networks where multicast discovery is unavailable or unreliable.

This service is not RTI Cloud Discovery Service and is not a full DDS
discovery-server implementation. It does not modify RTPS packets, rewrite
locators, handle NAT traversal, or implement RTPS Security. It only provides a
central rendezvous point that RTI Connext participants can target through
`initial_peers`. Data traffic still remains peer-to-peer between DDS
participants.

## Why Not Fast DDS Discovery Server?

Fast DDS Discovery Server is open source, but its server/client discovery model
is designed for Fast DDS participants. OpenDDS RtpsRelay is also useful
reference material, but it depends on OpenDDS configuration behavior. For this
workspace, the safer v1 path is an RTI Connext friendly SPDP relay that works
through normal `udpv4://...` initial peer locators.

References:

- RTI Cloud Discovery Service: https://community.rti.com/static/documentation/connext-dds/current/doc/manuals/addon_products/cloud_discovery_service/introduction.html
- Fast DDS Discovery Server: https://fast-dds.docs.eprosima.com/en/3.x/fastdds/discovery/discovery_server.html
- OpenDDS RTPS Relay: https://opendds.readthedocs.io/en/stable/devguide/internet_enabled_rtps.html

## Runtime

Default environment:

```text
DDS_DISCOVERY_BIND_ADDRESS=0.0.0.0
DDS_DISCOVERY_BASE_PORT=7400
DDS_DISCOVERY_DOMAINS=all
DDS_DISCOVERY_DOMAIN_ID_GAIN=250
DDS_DISCOVERY_PARTICIPANT_ID_GAIN=2
DDS_DISCOVERY_BUILTIN_MULTICAST_PORT_OFFSET=0
DDS_DISCOVERY_BUILTIN_UNICAST_PORT_OFFSET=10
DDS_DISCOVERY_SERVICE_PARTICIPANT_INDEX=0
DDS_DISCOVERY_TARGET_PARTICIPANT_INDEX_START=0
DDS_DISCOVERY_TARGET_PARTICIPANT_INDEX_END=32
DDS_DISCOVERY_MULTICAST_OBSERVER_ENABLED=true
DDS_DISCOVERY_MULTICAST_ADDRESS=239.255.0.1
DDS_DISCOVERY_ENDPOINT_TTL_SECONDS=30
DDS_DISCOVERY_REPLAY_CACHE_PER_ENDPOINT=1
DDS_DISCOVERY_MAX_ENDPOINTS_PER_DOMAIN=0
DDS_DISCOVERY_MAX_DATAGRAM_BYTES=65535
DDS_DISCOVERY_OUTBOUND_QUEUE_CAPACITY=8192
DDS_DISCOVERY_SEND_WORKER_COUNT=2
DDS_DISCOVERY_SOCKET_RECEIVE_BUFFER_BYTES=4194304
DDS_DISCOVERY_SOCKET_SEND_BUFFER_BYTES=1048576
DDS_DISCOVERY_PEER_PORT=8080
DDS_DISCOVERY_PEER_SERVICE_DNS=dds-discovery-peer.default.svc.cluster.local
DDS_DISCOVERY_GOSSIP_ENABLED=true
DDS_DISCOVERY_GOSSIP_INTERVAL_SECONDS=2
DDS_DISCOVERY_PEER_RESOLVE_INTERVAL_SECONDS=10
DDS_DISCOVERY_LOG_PACKETS=false
```

Set `DDS_DISCOVERY_GOSSIP_ENABLED=false` for a standalone local container so it
does not repeatedly resolve the Kubernetes peer service name.

The relay accepts UDP datagrams whose first four bytes are `RTPS`, registers
the source endpoint under the domain inferred from the local UDP port, replays
cached announcements to new endpoints in the same domain, and forwards each
discovery datagram to known endpoints except the source.

Discovery listener ports follow the RTI Connext DDS well-known port model.
With the default RTI values, built-in metatraffic ports are:

```text
builtin multicast discovery:
  port_base + domain_id_gain * domain_id + builtin_multicast_port_offset

builtin unicast discovery:
  port_base + domain_id_gain * domain_id
    + participant_id_gain * participant_index
    + builtin_unicast_port_offset
```

The default manifest does not enumerate UDP ports in the Kubernetes Service.
`dds-discovery` is a headless DNS rendezvous service, so RTI Connext resolves
the service DNS to Pod IPs and then uses its normal well-known discovery port
calculation. By default the service supports all RTI Connext domain IDs
`0-232`, listens on participant index `0`, and fans out to participant indexes
`0-32`. Use this relay locator from RTI Connext participants:

```text
[0]@builtin.udpv4://dds-discovery.default.svc.cluster.local
```

With the default configuration each domain has two service-side listen ports:
one builtin unicast relay port for the service participant index and one
builtin multicast observer port. The target participant index range is not a
listen socket range; it is the outbound fan-out range used when forwarding
discovery announcements to participants.

Participants that use only multicast do not automatically send discovery
traffic to this relay. If Kubernetes/CNI multicast works, those participants can
discover each other directly. With `DDS_DISCOVERY_MULTICAST_OBSERVER_ENABLED`,
the service also joins the configured multicast group and can display multicast
SPDP traffic that reaches its Pod.

For stability, receive and send paths are separated by a bounded queue. When
the queue is full the service applies backpressure instead of growing memory
without limit. Endpoint count, datagram size, UDP socket buffers, and send
worker count are configurable through the environment variables above.

The service runs as a 3-replica StatefulSet by default. Replicas discover each
other through the `dds-discovery-peer` headless service and exchange endpoint
snapshots over `/gossip`. The client-facing `dds-discovery` service is also
headless to avoid Kubernetes UDP Service port-range limitations and to let RTI
Connext use its official port mapping directly.

`DDS_DISCOVERY_MAX_ENDPOINTS_PER_DOMAIN=0` means no hard endpoint eviction.
Endpoints are removed by TTL only. Set a positive value only as an emergency
memory safety guard.

## Build

```powershell
dotnet build .\DDSDiscoveryService.sln
dotnet run --project .\tests\DDSDiscoveryService.Tests\DDSDiscoveryService.Tests.csproj
docker build -t dds-discovery:test -f .\Dockerfile .
```

For the local registry:

```powershell
docker tag dds-discovery:test localhost:5000/dds-discovery:latest
docker push localhost:5000/dds-discovery:latest
```

For the packaged release image used by WSL2 Kubernetes:

```powershell
docker load -i ..\release\dds-discovery\dds-discovery-image.tar.gz
docker tag signal-forge/dds-discovery-service:1.0.0 localhost:5000/dds-discovery-service:1.0.0
docker push localhost:5000/dds-discovery-service:1.0.0
```

The same registry container is usually reached as `localhost:5000` from
Windows/Docker and as `172.26.224.1:5000` from WSL2 Kubernetes. The release
manifest therefore pulls `172.26.224.1:5000/dds-discovery-service:1.0.0`.
If the Kubernetes runtime blocks HTTP registries, allow `172.26.224.1:5000` as
an insecure registry.

## Kubernetes

```powershell
kubectl apply -f .\k8s\dds-discovery.yaml
```

The manifest creates three Services:

- `dds-discovery`: headless client-facing DDS discovery DNS.
- `dds-discovery-peer`: headless peer/gossip DNS and internal HTTP peer channel.
- `dds-discovery-ui`: LoadBalancer for operator UI and HTTP diagnostics.

Any RTI Connext DDS participant can use the headless service DNS as an initial
peer locator. For example:

```text
[0]@builtin.udpv4://dds-discovery.default.svc.cluster.local
```

Using the relay path requires this Initial Peers locator. If a participant does
not send discovery traffic to the service DNS, the relay cannot discover,
forward, or display that participant. The DDS domain ID is not encoded in the
locator string. A participant on domain 2 still uses the same locator; RTI
Connext selects the domain-specific well-known ports from the participant's
domain ID.

Participants that use only default multicast discovery can still communicate if
the Kubernetes CNI forwards multicast. That is a separate multicast path, not
the relay path. If neither Initial Peers nor multicast delivery is available,
the service cannot discover the participant.

The included manifest intentionally avoids listing DDS UDP ports. Kubernetes
does not support compact UDP port ranges in a Service, and container `ports`
are not required for Pod-to-Pod UDP traffic. Keep NetworkPolicy/firewall rules
aligned with the RTI well-known ports for the domains and participant index
range you enable.

Health and metrics:

```text
GET /health/live
GET /health/ready
GET /metrics
GET /debug/endpoints
POST /gossip
```

Operator monitoring UI:

```text
GET /ui
GET /api/status
GET /api/endpoints?domain=0
```

With the LoadBalancer Service:

```powershell
kubectl get svc dds-discovery-ui
```

Then open:

```text
http://<EXTERNAL-IP>:8080/ui
```

The Blazor UI is intentionally summary-first. The dashboard polls lightweight
health and domain counters every 2 seconds by default, with 5/10 second and
paused modes available. Domain status is selected through a combo box so all
domains are not rendered at once. Endpoint details are refreshed for the
selected domain only, and cached RTPS datagram payloads are never exposed
through the UI or `/api/endpoints`.

## Integration Smoke Test

The smoke manifest is only an integration test composition. It deploys one
discovery pod and two ASAP workbench pods, then injects the DDS Initial Peers
settings into the ASAP pods through Kubernetes environment variables:

```powershell
kubectl apply -f .\k8s\asap-dds-discovery-smoke.yaml
kubectl get pods -l app=dds-discovery-smoke
kubectl get pods -l smoke=asap-dds-discovery
kubectl get svc asap-a-ui asap-b-ui
```

The smoke manifest creates:

```text
dds-discovery-smoke-0
asap-a
asap-b
asap-a-ui  port 5226 -> ASAP A
asap-b-ui  port 5227 -> ASAP B
```

Only this smoke manifest wires ASAP to the discovery service. Both ASAP pods
use:

```text
ASAP__DdsDiscoveryMode=PeerToPeer
ASAP__DdsInitialPeers=[0]@builtin.udpv4://dds-discovery.default.svc.cluster.local
```

In ASAP A and ASAP B, create DDS sessions with the same domain and message
definition. Start receive on one side and publish from the other, then reverse
the direction.

Discovery logs:

```powershell
kubectl logs statefulset/dds-discovery-smoke -f
```

Cleanup:

```powershell
kubectl delete -f .\k8s\asap-dds-discovery-smoke.yaml
```
