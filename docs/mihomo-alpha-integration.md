# Official Mihomo Alpha source-build integration

NetSpeed GameBoost's Clash subscription mode uses the source code maintained in the official [MetaCubeX/mihomo](https://github.com/MetaCubeX/mihomo/tree/Alpha) repository. The Windows application build compiles that source itself; it does not download and repackage a prebuilt upstream executable.

## Source pin

- Upstream: `https://github.com/MetaCubeX/mihomo`
- Branch: `Alpha`
- Exact commit: `faf5a5e0a2d72a31bac4de4f50e4f2250312fd23`
- Commit signature: verified by GitHub at the time this pin was inspected.
- Windows target: `windows/amd64`, `GOAMD64=v1` for broad x64 CPU compatibility.
- Build settings: `CGO_ENABLED=0`, `-tags with_gvisor`, `-trimpath`, stripped symbols.
- Runtime path: `Mihomo/mihomo.exe`.

The source pin is deliberate: builds are reproducible against a known commit and do not silently drift when Alpha advances. To upgrade, inspect the new Alpha commit, update the pin, and run the complete build and regression suite.

## Source-build pipeline

The Windows GitHub Actions workflow:
1. Checks out the official MetaCubeX/mihomo repository at the pinned Alpha commit.
2. Downloads Go modules and compiles the Windows x64 executable from the checked-out source using the upstream build tags.
3. Runs `mihomo.exe -v` as a binary smoke test.
4. Includes the exact corresponding source archive and GPL-3.0 license in the packaged application.

This is a source build, not a binary download. The source archive is included to accompany the distributed executable under GPL-3.0.

## Current desktop integration

- Import a Clash/Mihomo HTTPS subscription.
- Reject non-HTTPS URLs and redirects; cap downloaded profiles at 5 MiB.
- Accept YAML profiles and Base64-encoded YAML subscription responses.
- Store imported profiles under the current Windows user's Local AppData directory.
- Validate a profile with the compiled core's own config-test command before starting it.
- Run the selected profile as a managed child process and stop it when the desktop application exits.
- Subscription URLs are not stored in metadata or written to application logs.

## Scope and limitations

The current integration starts the source-built core with the imported profile. It does not silently change the Windows system proxy, enable TUN, create firewall rules, or configure ICS. Profiles that require administrator privileges or special external resources may fail to start and will report an error. TUN and system-wide routing require a separate explicit-consent workflow, elevation, route cleanup, IPv4/IPv6/DNS leak testing, and Windows 10/11 acceptance tests.

Mihomo configuration can define mixed/HTTP/SOCKS inbounds, proxy groups, rules, TUN, and an external controller. The app does not rewrite user profile semantics or claim those features are active unless the selected configuration and runtime actually enable them. Do not expose unauthenticated proxy listeners to public networks.

## Upstream references

- [Mihomo Alpha source](https://github.com/MetaCubeX/mihomo/tree/Alpha)
- [Pinned source commit](https://github.com/MetaCubeX/mihomo/tree/faf5a5e0a2d72a31bac4de4f50e4f2250312fd23)
- [Official build instructions](https://github.com/MetaCubeX/mihomo/blob/Alpha/README.md)
- [Official configuration docs](https://wiki.metacubex.one/)
- [Official TUN configuration](https://wiki.metacubex.one/config/inbound/tun/)
