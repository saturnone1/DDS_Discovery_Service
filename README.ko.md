# DDS Discovery Service

**한국어** · [English](README.md)

> 멀티캐스트 디스커버리를 쓸 수 없거나 불안정한 Kubernetes 네트워크에서 RTI Connext DDS 참가자들이 서로를 발견하도록 돕는 Active-Active RTPS/SPDP 릴레이입니다.

![.NET](https://img.shields.io/badge/.NET-9-512BD4)
![RTI Connext DDS](https://img.shields.io/badge/target-RTI%20Connext%20DDS-0F6CBD)
![Kubernetes](https://img.shields.io/badge/deploy-Kubernetes%20StatefulSet-326CE5)

RTI Cloud Discovery Service나 완전한 DDS 디스커버리 서버 구현이 **아닙니다**. RTPS 패킷 수정, 로케이터 재작성, NAT 통과, RTPS Security는 지원하지 않으며, 참가자가 `initial_peers`로 접속하는 집결 지점 역할만 합니다. 데이터 트래픽은 계속 참가자 간 P2P입니다.

## 주요 기능

- `RTPS`로 시작하는 UDP 데이터그램을 받아 로컬 포트로 도메인을 추론하고, 새 엔드포인트에 캐시된 공지를 재생하며, 발신자를 제외한 모든 알려진 엔드포인트로 전달합니다.
- RTI well-known 포트 모델을 따르며 기본적으로 도메인 `0-232`를 지원하고 참가자 인덱스 `0-32`로 팬아웃합니다.
- 기본 3 레플리카 StatefulSet이며 레플리카끼리 헤드리스 피어 서비스의 `/gossip`으로 엔드포인트 스냅샷을 교환합니다.
- 백프레셔가 있는 제한 송신 큐, TTL 기반 엔드포인트 만료, 소켓 버퍼·송신 워커 설정.
- 상태·메트릭과 요약 중심 Blazor 운영 UI. 캐시된 RTPS 페이로드는 노출하지 않습니다.

## 구조

```mermaid
flowchart LR
  p1[RTI 참가자 A] -- "initial_peers로 SPDP" --> r0[dds-discovery-0]
  p2[RTI 참가자 B] -- "initial_peers로 SPDP" --> r1[dds-discovery-1]
  r0 <-- "/gossip 엔드포인트 스냅샷" --> r1
  r1 <--> r2[dds-discovery-2]
  r0 -- "재생 + 전달" --> p2
  r1 -- "재생 + 전달" --> p1
  p1 <-. "데이터: P2P" .-> p2
```

## 빠른 시작

```powershell
dotnet build .\DDSDiscoveryService.sln
dotnet run --project .\tests\DDSDiscoveryService.Tests\DDSDiscoveryService.Tests.csproj
docker build -t dds-discovery:test -f .\Dockerfile .
kubectl apply -f .\k8s\dds-discovery.yaml
```

RTI Connext 참가자의 Initial Peers에 헤드리스 서비스를 지정합니다(도메인 ID는 로케이터에 포함되지 않습니다).

```text
[0]@builtin.udpv4://dds-discovery.default.svc.cluster.local
```

매니페스트는 `dds-discovery`(클라이언트용 헤드리스 DNS), `dds-discovery-peer`(헤드리스 가십 채널), `dds-discovery-ui`(운영 UI·진단용 LoadBalancer)를 만듭니다. 활성화한 도메인의 RTI well-known 포트에 맞춰 NetworkPolicy와 방화벽을 설정하십시오. 멀티캐스트만 쓰는 참가자는 릴레이를 거치지 않으며, CNI가 멀티캐스트를 전달하면 직접 서로를 발견할 수 있습니다.

단독 로컬 컨테이너에서는 `DDS_DISCOVERY_GOSSIP_ENABLED=false`로 설정해 Kubernetes 피어 서비스를 반복 조회하지 않게 하십시오.

### 엔드포인트

`GET /health/live`, `/health/ready`, `/metrics`, `/debug/endpoints`, `POST /gossip`. 운영 UI: `GET /ui`, `GET /api/status`, `GET /api/endpoints?domain=0`.

### 주요 설정(환경 변수)

| 변수 | 기본값 |
|---|---|
| `DDS_DISCOVERY_BASE_PORT` / `DOMAIN_ID_GAIN` / `PARTICIPANT_ID_GAIN` | `7400` / `250` / `2` |
| `DDS_DISCOVERY_DOMAINS` | `all` |
| `DDS_DISCOVERY_ENDPOINT_TTL_SECONDS` | `30` |
| `DDS_DISCOVERY_OUTBOUND_QUEUE_CAPACITY` / `SEND_WORKER_COUNT` | `8192` / `2` |
| `DDS_DISCOVERY_MULTICAST_OBSERVER_ENABLED` / `MULTICAST_ADDRESS` | `true` / `239.255.0.1` |
| `DDS_DISCOVERY_GOSSIP_ENABLED` / `GOSSIP_INTERVAL_SECONDS` | `true` / `2` |
| `DDS_DISCOVERY_PEER_SERVICE_DNS` | `dds-discovery-peer.default.svc.cluster.local` |

`DDS_DISCOVERY_MAX_ENDPOINTS_PER_DOMAIN=0`은 강제 축출을 끄고 TTL로만 만료시킵니다. 전체 목록은 `src/DDSDiscoveryService` 소스를 참고하십시오.

## 통합 스모크 테스트

`k8s/asap-dds-discovery-smoke.yaml`, `k8s/asap-dds-multicast-smoke.yaml`은 테스트 전용 구성으로, 디스커버리 파드 1개와 워크벤치 파드 2개를 `initial_peers`로 연결합니다.

## 요구 환경

.NET 9 SDK, Docker, Kubernetes 클러스터. 클라이언트는 RTI Connext DDS 참가자입니다.

## 라이선스

저장소에 라이선스 파일이 없어 기본적으로 모든 권리가 소유자에게 있습니다. 설계 참고: RTI Cloud Discovery Service, Fast DDS Discovery Server, OpenDDS RtpsRelay 문서(코드로 사용하지 않음).
