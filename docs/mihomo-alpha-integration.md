# Official Mihomo Alpha integration

NetSpeed GameBoost's Clash subscription mode uses the official Windows x64 binary from [MetaCubeX/mihomo](https://github.com/MetaCubeX/mihomo/tree/Alpha), not a third-party repack.

## Reproducible runtime pin

- Upstream branch: `Alpha`
- Pinned source commit: `faf5a5e0a2d72a31bac4de4f50e4f2250312fd23`
- Upstream release asset: `mihomo-windows-amd64-alpha-faf5a5e.zip`
- SHA-256: `b3633f9879a74cdd77ce24577a5dddf5dae72b6ac36d1127f2c8daf0ccb36509`
- Runtime path in the installed application: `Mihomo/mihomo.exe`

The Windows packaging workflow downloads this exact upstream asset, verifies its SHA-256 before extraction, bundles the runtime and upstream license, and executes `mihomo.exe -v` as a smoke test. Updating to a newer Alpha commit requires updating the commit, asset name, and verified digest together. The upstream project is licensed under GPL-3.0; the installer must include the license and identify the exact corresponding source commit. The upstream project license is GPL-3.0; the package includes its license and a pointer to the exact corresponding source commit.

## Current desktop integration

- Import a Clash/Mihomo HTTPS subscription.
- Reject non-HTTPS URLs and redirects; cap downloaded profiles at 5 MiB.
- Accept YAML profiles and Base64-encoded YAML subscription responses.
- Store imported profiles under the current Windows user's Local AppData directory.
- Validate a profile with the Mihomo core's own config-test command before starting it.
- Run the selected profile as a managed child process and stop it when the desktop application exits.
- Subscription URLs are not stored in metadata or written to application logs.

## Scope and limitations

The current integration starts the official Mihomo core with the imported profile. It does not silently change the Windows system proxy, enable TUN, create firewall rules, or configure ICS. Profiles that require administrator privileges or special external resources may fail to start and will report an error. TUN and system-wide routing require a separate explicit-consent workflow, elevation, route cleanup, IPv4/IPv6/DNS leak testing, and Windows 10/11 acceptance tests.

Mihomo's configuration can define mixed/HTTP/SOCKS inbounds, proxy groups, rules, TUN, and an external controller. The app does not rewrite user profile semantics or claim those features are active unless the selected configuration and runtime actually enable them. Do not expose unauthenticated proxy listeners to public networks.

## Upstream references

- [Mihomo Alpha branch](https://github.com/MetaCubeX/mihomo/tree/Alpha)
- [Official releases](https://github.com/MetaCubeX/mihomo/releases)
- [Inbound configuration](https://github.com/MetaCubeX/Meta-Docs/blob/main/docs/config/inbound/index.md)
- [TUN configuration](https://github.com/MetaCubeX/Meta-Docs/blob/main/docs/config/inbound/tun.md)
- [External controller API](https://github.com/MetaCubeX/Meta-Docs/blob/main/docs/config/general.md)
