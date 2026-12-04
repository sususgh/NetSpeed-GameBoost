# Windows Hiddify desktop integration

## Product direction

Add Hiddify as a separate, optional Windows desktop client in NetSpeed GameBoost. Upstream project: https://github.com/hiddify/hiddify-app.

Hiddify is already a complete cross-platform desktop application for Windows, macOS and Linux. It is built around sing-box and supports multiple proxy protocols and subscription formats, including Clash and sing-box formats. It must be integrated as an external desktop client, not treated as a new low-level protocol or as a game-acceleration node.

## Windows support and packaging

- Supported upstream baseline: Windows 10 version 1809 or later, and Windows 11, x64.
- Prefer the official portable x64 ZIP for side-by-side packaging when its release asset and checksum are available.
- If the portable package cannot be verified or redistributed in the intended bundle, expose an explicit download/open action to the official Hiddify release page instead of silently downloading an unverified binary.
- Do not rebuild Hiddify from source in the first integration pass. Upstream's own Windows build uses Flutter and has a dedicated preparation/build workflow; a source build should be a separate reproducible pipeline with pinned Flutter, dependencies, submodules and core artifacts.
- Preserve upstream notices, licenses, and source-offer obligations for every bundled component. Verify the exact license files from the pinned upstream revision before packaging.
- Verify SHA-256 for downloaded release artifacts before installation or launch. Never use a floating latest URL as a trusted build input without resolving and recording the exact release tag, asset name and checksum.

## Desktop integration requirements

1. Add a dedicated **Hiddify** navigation item in the Windows app.
2. Launch Hiddify as an independent process and show its running/closed state.
3. Keep Hiddify's profiles, subscription credentials, logs and application data in its own upstream-managed data directory. Do not copy secrets into NetSpeed logs.
4. Provide clear actions to open the official release page and, only after checksum verification, install or launch the packaged portable build.
5. Detect likely conflicts before starting another network-owning client. Do not silently stop Clash Alpha, sing-box, FlClash, Hiddify, OpenRung or a user's unrelated VPN.
6. Explain that only one full-device TUN/VPN client should normally own the default route at a time. Proxy-only modes may coexist only when ports and routing are explicitly configured.
7. Do not silently modify Windows system proxy, DNS, routes, firewall rules or Internet Connection Sharing.
8. Stop only the Hiddify process started and owned by this application; do not kill unrelated Hiddify processes.

## Relationship to other engines

| Module | Runtime | Role |
|---|---|---|
| Clash Alpha | MetaCubeX Mihomo Alpha | Clash-compatible YAML profiles and policy groups |
| FlClash | FlClash desktop app (Mihomo-based) | Independent full desktop client |
| sing-box | SagerNet sing-box | Managed JSON proxy/VPN core |
| Hiddify | Hiddify desktop app (sing-box-based) | Independent full desktop client with subscription/profile UX |
| OpenRung VPN | OpenRung client | Independent full-device VPN relay |
| Game acceleration | Qualified game relay only | Game-specific TCP/UDP forwarding |

Hiddify and the separately managed sing-box core overlap at the engine layer. They must not be started together in TUN/full-device mode by default. Hiddify's embedded core is owned by Hiddify and must not be replaced or controlled by NetSpeed's sing-box manager.

## Game-acceleration truthfulness

Hiddify's automatic server selection and proxy latency checks do not prove that a node accelerates a particular game. Do not label ordinary proxy/VPN servers as game nodes. A game-acceleration claim requires a separately qualified relay, game-specific TCP/UDP path validation, and measured in-game latency/loss results.

## Acceptance checks

- Confirm the exact upstream Windows x64 release asset and SHA-256.
- Verify the portable package starts on Windows 10 1809+ and Windows 11 x64.
- Verify Hiddify profiles and credentials remain in its own data store.
- Verify the launcher reports startup failure and exit status accurately.
- Verify conflict warnings appear before another full-device TUN/VPN client is started.
- Verify closing NetSpeed does not terminate Hiddify unless the user explicitly chose managed shutdown.
- Test with an authorized real subscription on Windows before claiming successful external connectivity.
