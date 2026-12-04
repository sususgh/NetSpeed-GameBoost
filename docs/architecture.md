# Architecture

## Product catalogs and operating modes

One Windows desktop client exposes four distinct connection types. They are separate catalogs with separate adapters, runtime processes, configuration stores, status, and disconnect/cleanup paths.

| Type | Catalog | Runtime | Traffic scope | Purpose |
|---|---|---|---|---|
| VPN | `vpn` | VPN provider (currently OpenRung; WireGuard support where configured) | Full-device tunnel | General internet access through a VPN exit |
| V2Ray subscription | `proxy-v2ray` | Xray-compatible core | System proxy / supported proxy routing | Import and use V2Ray-family proxy nodes |
| Clash subscription | `proxy-clash` | Mihomo-compatible core | Clash rules and policy groups | Import Clash/Mihomo profiles and subscriptions |
| Game relay | `game-relay` | Dedicated authorized game relay and game-only route engine | Selected game traffic only | Improve a game's path to its game region |

**V2Ray and Clash are not VPN nodes and must never be shown in the VPN node catalog.** They are also not game-acceleration nodes. A proxy core may optionally expose a TUN mode in a future implementation, but that does not make its subscription a VPN provider or prove game-specific routing. The UI must label the actual traffic mode and scope.

## VPN mode

- Discover only nodes from VPN providers.
- Connect through the provider's full-tunnel implementation.
- Clearly show that system traffic is routed through the VPN tunnel.
- Do not label VPN nodes as game-acceleration nodes.

## V2Ray subscription mode

- Import a user-provided subscription URL or supported local configuration.
- Parse supported V2Ray-family schemes only when the selected Xray-compatible core supports them (for example VMess, VLESS, Trojan, Shadowsocks, and supported transport/security combinations).
- Display provider/profile name, node, region, protocol, subscription update time, expiry if supplied, and measured latency.
- Keep subscription credentials local and redact URLs/tokens from logs.
- Do not silently convert a V2Ray proxy profile into a full-device VPN.

## Clash subscription mode

- Import a user-provided Clash/Mihomo YAML profile or subscription URL.
- Validate the profile against the selected Mihomo core before activating it.
- Preserve proxy groups, rule providers, rules, DNS settings, and profile semantics where supported by the core.
- Display groups and policies from the actual loaded profile; do not invent nodes or flatten policy groups into a fake list.
- Keep profile secrets local and redact subscription URLs and credentials from logs.
- Distinguish system proxy, TUN, and rule-based routing modes in the UI.

## Game acceleration mode

- Show only independently qualified game-relay nodes.
- Route only traffic belonging to the selected game/profile through the selected game relay; unrelated applications must retain their normal routes.
- Do not start or leave running the full-device VPN tunnel or proxy runtime in this mode unless the user explicitly selects a separately labeled proxy mode.
- A generic VPN or V2Ray/Clash proxy is not automatically a game accelerator.
- If no qualified game nodes are available, show "暂无可用游戏加速节点" rather than displaying unrelated proxy/VPN nodes or fabricated endpoints.

## Isolation and safe switching

- The user explicitly selects one connection type at a time: VPN, V2Ray, Clash, or Game Relay. Do not silently chain or combine them.
- Before changing type while connected, stop the active runtime and verify that its routes, system proxy settings, TUN adapter, and child processes are cleaned up.
- Do not start the new runtime until the previous one is confirmed stopped. If cleanup cannot be verified, block switching and show an actionable error.
- Keep separate typed catalogs, providers, configuration storage, and status for all four types.
- Persist the selected type, but do not silently auto-connect after application restart.
- Never expose subscription URLs, access tokens, private keys, or profile credentials in logs, crash reports, or screenshots.

## Network sharing to phones

- The Windows sharing feature is a separate capability from node type selection.
- In VPN mode, the user may explicitly share the PC's VPN egress to a phone over Windows Mobile Hotspot/ICS, after verifying the actual upstream and hotspot interfaces and route/NAT behavior.
- In V2Ray or Clash mode, phone sharing requires an explicitly supported LAN proxy listener and phone proxy configuration/QR pairing; Windows ICS alone does not automatically share an application-level proxy.
- In game-relay mode, sharing game traffic requires a phone-side client or a supported device-level routing policy. Windows hotspot cannot identify which Android app generated a packet.
- Do not claim sharing is active until a phone-side connectivity test confirms the expected egress. Provide a one-click stop/cleanup path.

## Planned components

1. Diagnostics: interface counters, DNS timing, ICMP/TCP probes, jitter and loss calculations.
2. Game profiles: user-selected executable/process profiles; process discovery alone does not provide per-process routing.
3. Route engine: separate interfaces for full-tunnel VPN, local proxy, Clash policy routing, and game-only routing.
4. Runtime managers: independently managed VPN, Xray-compatible, Mihomo-compatible, and game-relay providers; use signed/audited upstream binaries and supported protocols.
5. Subscription manager: import, validate, refresh, expiry handling, profile backup, and credential redaction.
6. UI telemetry bus: typed snapshots delivered from background services to the WPF dispatcher.
7. Node catalogs: distinct typed catalogs and qualification policies; never merge them into one untyped list.

## Game relay qualification

A node is not a game-acceleration node merely because it has an IP address or responds to a TCP probe. It must have an authenticated relay service, verified TCP and UDP forwarding, measured latency/jitter/loss/throughput from the user's network, a reachable target game region, a known operator and load, and a tested failure/fallback path. Per-game routing must be verified to leave unrelated application traffic on its normal route.

## Design constraints

- The desktop app must remain useful without a phone.
- Measurements must come from actual operating-system/network observations.
- Missing data is displayed as unavailable, never fabricated.
- CDN caching is not a generic solution for real-time game UDP traffic.
- A successful VPN/proxy connection is not proof of game acceleration.
- A successful game process scan is not proof that its traffic is routed through a relay.
