# Architecture

## Current scaffold
- **Desktop UI:** WPF on .NET 8 for Windows 10/11.
- **Telemetry:** Windows .NET network-interface counters sampled once per second.
- **Presentation:** XAML dashboard. The topology graphic is explicitly illustrative until real node telemetry is connected.

## Product operating modes

NetSpeed GameBoost has one client and two mutually exclusive operating modes. The VPN mode switch selects the mode; it is not itself a connect/disconnect button.

### VPN switch ON — VPN mode
- Show and discover only VPN-capable nodes from VPN providers.
- Connect through the VPN provider's full-tunnel implementation (currently the OpenRung integration).
- Clearly show that this mode routes system traffic through the VPN tunnel.
- Do not label these nodes as game-acceleration nodes or claim game-specific optimization.

### VPN switch OFF — Game acceleration mode
- Show and discover only game-acceleration nodes that have passed the game-relay acceptance checks below.
- Route only traffic belonging to the selected game/profile through the selected game relay. Unrelated applications must retain their normal routes.
- Do not start or leave running the full-device VPN tunnel in this mode.
- OpenRung volunteer VPN relays are not eligible to appear as game-acceleration nodes unless a separate, independently verified game-relay service and routing path has been implemented and tested.
- If no qualified game nodes are available, show an explicit empty state ("暂无可用游戏加速节点") rather than displaying VPN nodes or fabricated endpoints.

### Safe mode switching
- The mode switch selects the desired operating mode; a separate Connect action establishes the selected mode.
- Before changing modes while connected, stop the active provider and verify that its tunnel/routes have been cleaned up.
- Do not start the new provider until the previous provider is confirmed stopped. If cleanup cannot be verified, block the switch and show an actionable error.
- Persist the user's selected mode, but do not silently auto-connect after application restart.
- UI states must identify the active mode and provider independently: Off, Discovering, Testing, Connecting, Connected, Stopping, and Failed.

## Planned components
1. Diagnostics: interface counters, DNS timing, ICMP/TCP probes, jitter and loss calculations.
2. Game profiles: user-selected executable/process profiles; process discovery alone does not provide per-process routing.
3. Route engine: a narrow interface around separate game-only and full-tunnel routing providers. Any route changes require explicit user consent and elevated service design.
4. Tunnel providers: independently managed VPN and game-relay providers; use separately audited protocol implementations and never implement cryptography ad hoc.
5. UI telemetry bus: typed snapshots delivered from background services to the WPF dispatcher.
6. Node catalogs: separate typed catalogs and qualification policies for VPN nodes and game-acceleration nodes. Never merge the catalogs into one untyped list.

## Game relay qualification

A node is not a game-acceleration node merely because it has an IP address or responds to a TCP probe. It must have an authenticated relay service, verified TCP and UDP forwarding, measured latency/jitter/loss/throughput from the user's network, a reachable target game region, a known operator and load, and a tested failure/fallback path. Per-game routing must be verified to leave unrelated application traffic on its normal route.

## Design constraints
- The desktop app must remain useful without a phone.
- Measurements must come from actual operating-system/network observations.
- Missing data is displayed as unavailable, never fabricated.
- CDN caching is not a generic solution for real-time game UDP traffic. Game optimization focuses on path measurement, routing, and authorized relays.
- A successful VPN connection is not proof of game acceleration. A successful game process scan is not proof that its traffic is routed through a relay.
