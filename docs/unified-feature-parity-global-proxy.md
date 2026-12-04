# NetSpeed GameBoost — unified desktop feature parity and global proxy mode

## Product requirement

NetSpeed GameBoost is the product. Mihomo Alpha, FlClash, Hiddify and sing-box are upstream engines/clients whose useful user-facing capabilities should be consolidated into one coherent Windows desktop experience. Do not merely place four unrelated launch buttons in the app and call that feature parity.

Implement the common capabilities natively in the NetSpeed UI where practical, and use the correct upstream engine/API for runtime behavior. Preserve each upstream license, notices, attribution and source obligations. Do not copy proprietary assets or claim full parity until each acceptance test passes.

## Required traffic modes

Expose a clear mode selector in the main VPN/acceleration panel:

1. **Rule / Smart mode** — route each connection according to ordered domain, IP, process and rule-set rules. Allow DIRECT and proxy policies to coexist.
2. **Global Proxy mode** — send every connection that has entered the selected proxy engine through one selected proxy policy/node (the GLOBAL policy). The user must be able to choose the global policy/node and see which one is active.
3. **Direct mode** — send traffic that entered the engine directly to its destination without using a remote proxy.
4. **Full-device VPN (TUN)** — capture traffic from applications that do not honor Windows system proxy settings and route it through the selected Rule, Global or Direct policy. Requires elevated permission where Windows requires it.
5. **System Proxy mode** — configure Windows system proxy for applications that honor it; clearly warn that games and other non-proxy-aware apps may bypass it.
6. **Local Proxy / Proxy-only mode** — expose local HTTP, SOCKS and mixed listeners with configurable ports, LAN access and optional authentication. No system-wide routing is implied.

Important distinction: Global Proxy is an outbound policy, while TUN/VPN and System Proxy are traffic-ingress methods. They are separate controls and must be composable. For example, Full-device VPN + Global Proxy means all captured device traffic uses the selected global proxy. Global Proxy alone must never be advertised as capturing every Windows application.

Default behavior:
- First launch: Rule / Smart mode; no automatic system-wide takeover until the user explicitly enables a traffic-ingress mode.
- Show a confirmation and explain the route impact before enabling TUN, changing system proxy, DNS or routes.
- Save the previous Windows proxy/DNS/route state where the app changes it, and restore it on disconnect, crash recovery and uninstall.
- Never silently terminate another VPN or network client. Detect likely TUN/default-route conflicts and ask the user to choose which client should own the route.

## Consolidated feature matrix

### Profile and subscription management
- Import local files and remote subscription URLs.
- Support Clash/Mihomo YAML, sing-box JSON, Hiddify-supported subscription formats, V2Ray share links/base64 lists and supported protocol share links.
- Automatic subscription refresh with configurable interval, last-update time, expiry/traffic metadata when the provider exposes it, and clear parse/error reporting.
- Multiple profiles, rename, duplicate, enable/disable, export, backup/restore and WebDAV sync.
- Built-in safe editor with local overrides that do not overwrite the remote subscription source.
- Validate configs before activation; show actionable diagnostics and never log subscription secrets.

### Proxy nodes and policy groups
- Search/filter nodes by name, protocol, region/tag and latency.
- Manual node selection and policy groups.
- URL-test/latency-test groups, fallback and load-balance groups where supported by the selected engine/config.
- Real measured RTT, test URL, test time, timeout and failure state; never fabricate latency or online status.
- Global policy selection must be one-click accessible in Global Proxy mode.
- Show current active outbound and route decision for a selected connection.

### Routing and game controls
- Rule sets by domain, IP/CIDR, GeoIP/GeoSite where supported, process name/path and network type.
- Per-application include/exclude routing on Windows where the selected engine and platform API can enforce it; explicitly mark unsupported rules.
- Game profiles for executable detection, per-game route policy, UDP/TCP handling, DNS policy and optional dedicated relay selection.
- Per-game measurements: RTT, jitter, packet loss and route/outbound. Do not claim game acceleration based only on proxy handshake latency.
- A game relay is a separate qualified service/path, not an ordinary VPN node. Do not invent free nodes or relay endpoints.

### DNS and network
- DNS upstream profiles, encrypted DNS options supported by engine, fake-IP/redir-host options where supported, DNS cache controls and DNS query visibility.
- DNS leak test and route diagnostics with clear test method and timestamp.
- TUN interface controls, MTU, stack, strict-route/auto-route and IPv6 behavior where supported by engine.
- Connection sharing / LAN access with explicit bind address, port and optional authentication; default off.
- Safe route and proxy recovery after crash or forced termination.

### Runtime observability and UI
- Live upload/download rate, total traffic, per-process/per-connection usage where available.
- Active connections, request list, DNS queries, route decisions, current outbound and logs.
- Search/filter/export diagnostics; redact credentials, authorization headers and subscription URLs by default.
- System tray, global hotkeys, start minimized/on login, clear connect/disconnect state.
- Chinese and English UI, light/dark themes, accessible status and clear error logger.
- Classic and technology UI themes must expose the same functionality.

### Hiddify-specific capabilities
- Support its documented protocol/subscription compatibility through Hiddify's own client/core where required.
- Provide optional chain/extra-security and proxy-unblocker features only when the exact Hiddify build supports them; show performance trade-offs.
- WARP/Psiphon/DNSTT/Soar/MasterDNS/other Hiddify-specific transports must be treated as optional upstream features, not assumed to be available in the stock sing-box build.
- Show subscription usage/expiry only when supplied by provider metadata.

### FlClash/Mihomo-specific capabilities
- Full proxy group and rule management, config override, profile editor, connection/request/DNS/log views, WebDAV backup, desktop tray and hotkeys.
- Preserve Clash YAML compatibility and Mihomo-specific behavior.
- Rule, Global and Direct modes must map to the actual active Mihomo runtime, not just a UI toggle.

### sing-box-specific capabilities
- Native JSON profiles, supported inbound/outbound/routing/DNS options, route-set support and runtime diagnostics.
- Do not silently rewrite user JSON into an incompatible schema.
- Hiddify's embedded sing-box fork and upstream SagerNet sing-box are distinct builds; do not assume every Hiddify extension exists in stock sing-box.

### OpenRung / game relay
- Keep the existing dedicated relay path separate from generic proxy/VPN engines.
- Report the relay as game acceleration only after endpoint reachability, UDP/TCP forwarding and real game-path measurements pass.
- Never represent a generic proxy node as an OpenRung/game relay.

## Runtime ownership and conflict policy

- Only one full-device TUN/VPN runtime should own the default route at a time unless an explicitly designed chained topology is configured.
- Do not start Hiddify TUN and NetSpeed-managed sing-box TUN together by default: Hiddify owns its embedded core.
- FlClash owns its embedded Mihomo process; do not launch a second Mihomo against the same ports/config/data directory.
- Managed Mihomo Alpha, managed sing-box, FlClash, Hiddify and OpenRung must have distinct data directories, ports, process ownership and lifecycle tracking.
- Never kill unrelated processes. Only stop a process instance started and tracked by NetSpeed.
- System proxy, DNS, route, firewall and ICS changes require explicit consent, rollback data and recovery tests.

## Delivery plan and truthful status

Deliver in independently testable phases:
1. Main mode model and UI: Rule / Global Proxy / Direct, separately composed with TUN / System Proxy / Local Proxy.
2. Unified profile, subscription, node and proxy-group manager.
3. Runtime adapters for Mihomo and sing-box; Hiddify and FlClash as independent managed clients where their own runtime is required.
4. DNS, connection monitor, logs, backup/restore and tray.
5. Windows per-process/game routing and qualified game-relay integration.
6. Windows 10/11 integration tests, installer packaging, rollback/crash recovery and release signing/checksums.

A requirement is not complete because it appears in this document or a button exists. Mark a feature complete only after implementation, automated test and a real Windows acceptance test. Publish a feature matrix with Implemented / Partial / Not implemented / Platform limitation status.

## Global Proxy acceptance tests

- In Mihomo, switch runtime mode to global and select a concrete GLOBAL policy; verify every connection entering the core uses that policy.
- In sing-box, implement equivalent global behavior using an explicit global route policy/default outbound; do not pretend Mihomo's GLOBAL selector exists natively in sing-box.
- Verify Global Proxy + TUN captures a non-proxy-aware test application and routes it through the selected outbound.
- Verify Global Proxy + System Proxy affects only proxy-aware applications and clearly documents bypasses.
- Verify Direct mode bypasses remote proxy while preserving intended DNS/route policy.
- Verify switching modes while connected updates runtime configuration without leaving stale routes.
- Verify disconnect, crash and app exit restore the user's original system proxy, DNS and route state.
- Verify no fake RTT, no fabricated node health and no false game-acceleration claims.
