# Provider integration, subscriptions, and self-hosting

This guide describes distinct connection types. It is an implementation contract, not a claim that any provider or server is currently online.

## 1. Four separate catalogs

| Catalog | Purpose | Runtime | Traffic scope |
|---|---|---|---|
| VPN | General internet access | VPN provider / WireGuard / OpenRung | Full device tunnel |
| V2Ray | V2Ray-family proxy subscriptions | Xray-compatible core | Local/system proxy or explicitly configured proxy routing |
| Clash | Clash/Mihomo profiles and subscriptions | Mihomo-compatible core | Rules, groups, and optional supported TUN mode |
| Game relay | Improve a selected game's path | Authorized TCP/UDP game relay | Selected game traffic only |

Never place V2Ray or Clash subscription entries in the VPN catalog. Never classify either as a game accelerator just because it connects successfully. TUN support in a proxy core is a traffic-capture capability, not proof that the service is a VPN provider or that it improves a game route.

## 2. V2Ray subscription support

### Import formats
- User-pasted subscription URL (HTTPS preferred).
- User-selected local configuration file.
- Individual supported share links, subject to the installed Xray-compatible core's actual protocol support.

### Protocol compatibility
The UI may advertise only protocols supported by the pinned Xray-compatible core version. Candidate schemes include VMess, VLESS, Trojan, Shadowsocks, and supported transports/security options. Reality, TLS, WebSocket, gRPC, and other options must be validated against that exact core build; do not accept a profile merely because its URI parses.

### Required behavior
- Validate URL scheme and reject unsafe local/private destinations unless the user explicitly imports a local file.
- Fetch subscriptions with TLS certificate validation, bounded response size, timeout, and redirect limits.
- Parse and validate every node; report skipped/unsupported entries instead of silently fabricating them.
- Keep subscription URL and credentials encrypted at rest where feasible; redact them from logs and crash reports.
- Refresh on user request and optional schedule; report last update, expiry if supplied, and failures.
- Provide per-node latency testing only when the node supports a meaningful probe; clearly distinguish TCP reachability from actual proxy egress testing.
- Start/stop the proxy core as a managed child process and verify it exits and releases ports on disconnect.
- Never silently set Windows system proxy or TUN mode. Explain the scope and ask before changing system settings.

## 3. Clash / Mihomo subscription support

### Import formats
- Clash/Mihomo YAML profile selected by the user.
- HTTPS subscription URL supplied by the user.
- Local profile file.

### Required behavior
- Parse YAML safely with bounded size and no arbitrary object deserialization.
- Validate the profile using the pinned Mihomo core's config-check command before activation.
- Preserve proxy groups, rules, rule providers, DNS, and supported profile features. Show the effective configuration reported by the core.
- Show policy groups and their selectable members; do not flatten them into a fabricated list of independent servers.
- Support profile update, local backup, expiry/last-update status, and explicit error reporting.
- Redact credentials and subscription URLs from logs.
- Clearly distinguish system proxy, rule-based routing, and TUN mode. TUN mode requires elevated permissions and explicit consent; it is not the same as the separate VPN provider mode.
- Start/stop Mihomo as a managed child process and verify process/port/route cleanup.

## 4. Core distribution and supply-chain requirements

- Pin exact supported Xray and Mihomo release versions; do not download an unpinned "latest" binary at runtime.
- Fetch binaries only from official upstream release channels.
- Verify published checksums and signatures when available; fail closed if verification fails.
- Record version, source URL, checksum, and license notices in the release manifest.
- Keep core binaries separate from user subscription data.
- Do not embed provider credentials, subscription URLs, private keys, or user profiles in the installer or repository.
- Respect each core's license and include required notices.

## 5. Third-party VPN provider onboarding

A provider can be integrated only through a documented and authorized API/SDK, provider-issued profile, or approved client. Required capabilities include authenticated discovery/session setup, supported Windows tunnel implementation, region/operator/protocol metadata, and reliable disconnect/route cleanup.

## 6. Third-party game-relay provider onboarding

A game-relay provider must explicitly authorize this client and provide authenticated TCP and UDP forwarding, supported game-region targets, per-session credentials, expiry/revocation, latency/jitter/loss/throughput/load metrics, and a tested Windows game-only routing method. Unsupported providers must be labeled unsupported.

Suggested interfaces remain separate:
- `IVpnProvider`
- `IV2RaySubscriptionProvider`
- `IClashProfileProvider`
- `IGameRelayProvider`

## 7. Self-hosting a VPN node (Debian 12/13 or Ubuntu 22.04/24.04)

This optional path creates a full-tunnel WireGuard VPN exit, not a game-only accelerator or V2Ray/Clash subscription service.

### Prerequisites
- Linux VPS with sudo access and hosting-provider permission.
- Public IPv4 or correctly configured reachable IPv6.
- UDP port (example 51820) open in cloud and host firewalls.
- Stable endpoint and clear bandwidth policy.
- Keep SSH access available while changing firewall or forwarding settings.

### Install WireGuard tools

```bash
sudo apt update
sudo apt install -y wireguard wireguard-tools iptables
```

Enable IPv4 forwarding:

```bash
echo 'net.ipv4.ip_forward=1' | sudo tee /etc/sysctl.d/99-netspeed-wireguard.conf
sudo sysctl --system
ip -4 route show default
```

Generate and protect keys:

```bash
sudo install -d -m 700 /etc/wireguard
umask 077
wg genkey | sudo tee /etc/wireguard/server.key >/dev/null
sudo sh -c 'wg pubkey < /etc/wireguard/server.key > /etc/wireguard/server.pub'
sudo chmod 600 /etc/wireguard/server.key
sudo cat /etc/wireguard/server.pub
```

Create `/etc/wireguard/wg0.conf` using real keys and the actual public interface name:

```ini
[Interface]
Address = 10.77.0.1/24
ListenPort = 51820
PrivateKey = <SERVER_PRIVATE_KEY>
PostUp = iptables -t nat -A POSTROUTING -s 10.77.0.0/24 -o <PUBLIC_INTERFACE> -j MASQUERADE
PostDown = iptables -t nat -D POSTROUTING -s 10.77.0.0/24 -o <PUBLIC_INTERFACE> -j MASQUERADE

[Peer]
PublicKey = <CLIENT_PUBLIC_KEY>
AllowedIPs = 10.77.0.2/32
```

Protect and start:

```bash
sudo chmod 600 /etc/wireguard/wg0.conf
sudo systemctl enable --now wg-quick@wg0
sudo wg show
sudo systemctl status wg-quick@wg0 --no-pager
```

Open UDP 51820 in both firewalls. Configure a client key pair and profile. For full-tunnel IPv4/IPv6, route defaults only after IPv6 forwarding/firewall behavior is correctly configured. Test DNS, IPv4/IPv6 leaks, MTU, reconnect, and route cleanup.

### Security
- Never commit private keys, client configs, API tokens, subscription URLs, or preshared keys.
- Use one key per device and revoke lost devices.
- Patch the host, restrict SSH, monitor bandwidth, and document abuse handling.
- Do not expose private keys in logs or support bundles.

## 8. Self-hosting a game relay is separate

A WireGuard server does not provide game-only acceleration. A game relay additionally requires an authorized daemon, authenticated TCP/UDP forwarding, per-game traffic steering, per-client isolation, rate limits, telemetry, route cleanup, and real game-session tests. Do not inject into or tamper with anti-cheat software.

## 9. Release acceptance

- [ ] VPN, V2Ray, Clash, and game-relay catalogs are separate.
- [ ] Import validation and error reporting tested for each subscription format.
- [ ] Core binaries pinned and checksum/signature verified.
- [ ] Credentials and subscription URLs redacted from logs.
- [ ] Connect/disconnect and process/port/route cleanup tested.
- [ ] Windows system proxy/TUN changes require explicit consent.
- [ ] Phone sharing has an actual end-to-end phone egress test.
- [ ] Game relay passes TCP/UDP and selected-game-only routing tests.
- [ ] Provider authorization, terms, privacy, and abuse contact documented.
