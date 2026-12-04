# NetSpeed GameBoost

NetSpeed GameBoost is a Windows 10/11 x64 desktop application built with .NET 8 and WPF.

## Current verified product scope

The current application provides:
- Live local network upload/download rate monitoring.
- User-managed game process profiles and process-presence observation.
- TCP/UDP endpoint observation through the Windows connection table (not packet payload capture).
- Bounded ICMP route diagnostics with latency, jitter, packet-loss measurements and a heuristic quality score.
- TCP connect checks for observed endpoints and user-entered relay endpoints.
- DNS-over-HTTPS comparisons using TLS certificate validation; no fallback to plaintext DNS.
- Local network-health monitoring, route history and CSV diagnostic export.

## OpenRung VPN and live node directory

The Windows client bundles the pinned, upstream OpenRung client engine and its signed-broker discovery helper. The Nodes panel fetches the current signed relay directory, verifies it through the upstream broker client, probes/ranks candidates, and refreshes automatically every five minutes while the panel is open (or immediately when opened or manually refreshed). It does not ship hard-coded or fabricated node addresses.

Selecting a discovered relay starts the upstream OpenRung client in full-device TUN mode. The app requests Windows administrator consent, waits for the upstream engine's connected state, streams diagnostic output, and closes the client through its graceful stdin-EOF shutdown path so tunnel cleanup can finish. A directory entry is only a currently advertised candidate: actual connection still depends on relay availability and the user's network. An empty directory is reported as no available nodes, not disguised as an online list.

This is a client for the independent OpenRung relay network; it is not a self-operated VPN server fleet or a promise of game acceleration. The current build does not implement per-game split tunnelling or a product-owned kill switch. A successful CI build and unit test are not a substitute for a live Windows 10/11 tunnel handshake, route/DNS/IPv6 leak checks, and real-game acceptance testing. Do not claim those checks have passed until they are run on a real Windows device.

The separate WireGuard adapter remains available for importing a configuration from a VPN provider and managing the official WireGuard for Windows tunnel service. The local relay catalogue remains a diagnostic tool for user-entered endpoints; its TCP check alone does not prove authenticated forwarding or UDP game performance.

## Download

Download the latest verified Windows x64 installer and portable ZIP from [GitHub Releases](https://github.com/sususgh/NetSpeed-GameBoost/releases). Each release includes SHA-256 checksums. The release workflow only publishes a GitHub Release when a version tag such as `v1.2.0` is pushed and the Windows build, self-contained publish, installer creation and package checks all succeed.

Pull requests and normal branch builds produce downloadable CI artifacts, not public releases.

## Requirements

- End users: Windows 10/11 x64. The installer is self-contained and is intended not to require a separately installed .NET runtime.
- Developers: .NET 8 SDK and Windows desktop/WPF build support.

## Developer build

```powershell
dotnet restore .\src\desktop-windows\NetSpeed.GameBoost.Desktop.csproj
dotnet build .\src\desktop-windows\NetSpeed.GameBoost.Desktop.csproj -c Release
dotnet run --project .\src\desktop-windows\NetSpeed.GameBoost.Desktop.csproj
```

## Privacy and security

- Network measurements and profile history are stored locally; no telemetry upload is implemented.
- DoH queries use HTTPS/TLS with normal certificate and hostname validation.
- Failed encrypted DNS checks do not downgrade to plaintext DNS.
- The application does not silently change Windows DNS, routes, proxy or firewall settings.
- Connection inspection uses Windows connection-table snapshots; short-lived connections may be missed.
- No custom root certificate is installed and TLS validation is not disabled.
- The application is not antivirus software and does not claim to provide a VPN kill switch.
- Do not import WireGuard configuration files from untrusted sources; they contain sensitive private-key material.

See `docs/security.md`, `docs/architecture.md` and `docs/vpn-relay-development.md` for implementation limits and security requirements.
