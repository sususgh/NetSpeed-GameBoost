# FlClash Windows desktop module

## Integration model

FlClash is a complete Flutter desktop proxy client, not a standalone VPN protocol core. It already bundles the Mihomo (Clash.Meta) core and provides profile management, proxy groups, delay tests, system proxy, TUN mode, request/DNS/log views, and a Windows tray experience.

NetSpeed GameBoost therefore packages FlClash as an independent desktop companion under `FlClash/FlClash.exe`. The NetSpeed sidebar launches that executable. It is not embedded as a WPF control and its settings/database remain owned by FlClash.

## Source build

- Repository: https://github.com/concord-net/FlClash
- Pinned source commit: `deba70d80d2af509171f9c6465de9d14719f0399`
- Release source version: `v0.9.5`
- Build toolchain: Flutter 3.50.1, Go 1.27.1, Rust stable, Windows x64, MinGW-w64 GCC as documented by upstream.
- Build command: `dart run tool/package.dart windows --targets zip --tag v0.9.5`
- Git submodules are checked out recursively and included in the corresponding source archive.
- GPL-3.0 license, README and corresponding source archive are included in the FlClash runtime folder.

No prebuilt FlClash executable is downloaded from Releases. The desktop app and its Mihomo core/helper are built from the pinned source tree.

## Desktop behavior

- New `FlClash 桌面端` navigation entry.
- Launches the bundled `FlClash/FlClash.exe` as a separate desktop process.
- FlClash keeps its own profiles, preferences, tray menu, proxy groups, connection/request/DNS views and logs.
- NetSpeed does not rewrite FlClash profiles or silently take over its system proxy.
- If the NetSpeed-managed Mihomo Alpha process is active, launching FlClash is blocked with a clear conflict warning.
- If FlClash is already running, the user is told to reopen it from the tray rather than spawn another instance.
- Starting the NetSpeed Mihomo Alpha UI while a FlClash process is detected is blocked to reduce duplicate-core and port conflicts.

## Engine separation

FlClash uses Mihomo internally. It is a full alternate UI/client for the Clash-compatible core, not a new proxy protocol and not a new independent VPN provider. It does not provide free relay servers or game-accelerator nodes.

| Module | What it is |
|---|---|
| Clash Alpha | NetSpeed's own UI around the pinned MetaCubeX Mihomo Alpha core |
| FlClash desktop | Independent upstream Flutter desktop client with its own Mihomo core and UI |
| sing-box | Separate SagerNet core using sing-box JSON configuration |
| OpenRung VPN | Separate OpenRung full-device VPN client |
| Game acceleration | Must use separately qualified game relay infrastructure |

Do not run FlClash and NetSpeed's Mihomo Alpha module at the same time. Both can try to bind common local proxy/API ports and change the system proxy/TUN routes. The launcher checks the managed state and visible FlClash process name; this is a user-experience guard, not a machine-wide lock against users launching external copies manually.

## Acceptance checks

1. Windows CI builds FlClash from the pinned source commit and recursive submodules.
2. The FlClash portable ZIP contains `FlClash.exe`, `FlClashHelperService.exe`, Flutter runtime files and `data/`.
3. The NetSpeed installer includes the FlClash folder recursively.
4. The sidebar launches FlClash from the installed application directory.
5. The launcher reports a missing runtime instead of silently doing nothing.
6. The launcher refuses to start FlClash while NetSpeed's Mihomo Alpha is running.
7. The NetSpeed Mihomo UI refuses to start while a FlClash process is detected.
8. Verify actual Windows 10/11 first launch, disclaimer, tray, profile import, node test, system proxy and TUN behavior before calling the module runtime-verified.
