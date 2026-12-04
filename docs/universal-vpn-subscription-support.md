# Universal VPN subscription support

## Product contract

NetSpeed GameBoost should accept multiple subscriptions from different providers without requiring the user to normalize them manually. A subscription source is independent from the runtime engine selected to run its profile.

The application must distinguish three concepts:

1. **Subscription format**: Mihomo/Clash YAML, sing-box JSON, provider-specific Base64 payload, or plain share links.
2. **Proxy protocol**: VLESS, VMess, Shadowsocks, Trojan, Hysteria/Hysteria2, TUIC, SOCKS, HTTP, WireGuard, OpenVPN, and other protocols only when the selected core actually implements them.
3. **Runtime engine**: Mihomo, sing-box, FlClash, or the independent OpenRung client. A detected format or protocol is not proof that a core can run it.

## Current code boundary

- Existing sing-box manager imports local JSON and HTTPS JSON subscriptions and runs the pinned sing-box `check`.
- Existing Mihomo Alpha manager imports HTTPS Clash/Mihomo YAML and validates it using the Mihomo executable.
- Existing FlClash launcher starts the separately packaged FlClash desktop application; it is not yet unified with the in-app profile catalogue.
- `SubscriptionFormatDetector` performs conservative offline classification of sing-box JSON, Clash/Mihomo YAML, Base64-wrapped payloads, and common share-link URI schemes.
- Detection does **not** convert share links into runnable profiles, guarantee support for every provider's private format, validate credentials, or establish that a node is reachable.

## Multi-subscription behavior required

Each provider source should have its own stable ID, display name, detected format, selected engine, enabled state, last update, expiry metadata when supplied, node count, and last error. Multiple sources can be stored and refreshed independently. The UI should show the source for every imported profile/node and permit filtering by source.

Subscription URLs and credentials are secrets. Store them using Windows DPAPI or Windows Credential Manager, never in source control, plaintext diagnostic logs, or crash reports. Never display full URLs after saving; redact query strings and user-info when showing diagnostics.

A provider update must be atomic: download into a bounded temporary buffer, classify, validate with the correct engine, then replace the last-known-good profile only after validation succeeds. On failure, preserve the previous working profile and show the reason without exposing credentials.

## Runtime safety

Only one application-managed full-device VPN/TUN runtime may own the system routes at a time. Before switching engines, stop the old runtime, verify its process has exited, and execute the engine-specific cleanup path. Do not silently change DNS, system proxy, firewall, or ICS settings without an explicit user action and a rollback path.

OpenRung shared relays remain a separate service and must not be mixed into user subscription sources. Game acceleration candidates must be explicitly qualified as game relays; an ordinary VPN node must never be labelled a game accelerator.

## Planned implementation stages

1. Complete the source catalogue and secure secret storage.
2. Connect YAML and sing-box JSON sources to their corresponding engine validators.
3. Add a provider share-link parser and explicit protocol capability matrix; reject unsupported schemes rather than guessing.
4. Convert only verified supported share-link entries to a generated sing-box profile, preserving the original payload and source mapping.
5. Add per-source refresh, node inventory, latency testing, filtering, and single-active-runtime enforcement.
6. Verify with synthetic fixtures and authorized provider subscriptions on Windows 10/11 before claiming live connectivity.
