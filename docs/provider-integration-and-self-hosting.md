# Provider integration and self-hosting

This guide defines how NetSpeed GameBoost can consume independently operated VPN and game-relay services. It is an implementation guide, not a claim that a provider or server is currently online.

## 1. Two catalogs, two purposes

Keep VPN and game-acceleration catalogs separate.

| Catalog | Purpose | Traffic scope | Eligible service |
|---|---|---|---|
| VPN | General internet access through a remote exit | Full device tunnel | A VPN provider or a self-operated WireGuard VPN |
| Game relay | Improve a selected game's path to its game region | Selected game traffic only | A game-relay provider with authenticated TCP and UDP forwarding |

A node must never appear in the game catalog merely because it is present in the VPN catalog. A VPN tunnel may be useful for testing connectivity, but it does not prove lower game latency or per-game routing.

## 2. Third-party provider onboarding

A provider can be integrated only when it offers a documented and authorized way to use its service. Acceptable integration inputs include:
- An official API or SDK for account authentication, node discovery, and session creation.
- A provider-issued configuration profile with documented import rights.
- A published relay protocol and an operator-approved endpoint directory.

Do not scrape private endpoints, reuse another user's credentials, bypass provider access controls, or ship credentials in the installer.

### Required VPN provider capabilities
- Authenticated node discovery and session establishment.
- A supported Windows tunnel implementation (for example, an official WireGuard configuration or provider client).
- Region, operator/provider identity, protocol, and last-checked time.
- Explicit disconnect and route cleanup behavior.

### Required game-relay provider capabilities
- Written authorization to use the relay network from this client.
- Authenticated TCP and UDP forwarding, with the supported game-region targets documented.
- Per-session credentials and an explicit expiry/revocation mechanism.
- Measured latency, jitter, packet loss, throughput, node load, and last verification time.
- A supported game-only routing method on Windows, plus a tested fallback that does not silently reroute unrelated applications.

If a provider cannot meet these requirements, list it as unsupported rather than presenting it as a working accelerator.

### Suggested provider adapter contract

Implement separate interfaces, not one generic node type:

- `IVpnProvider.DiscoverAsync()`, `ConnectAsync(nodeId)`, `DisconnectAsync()`, `GetStatus()`
- `IGameRelayProvider.DiscoverAsync(gameProfile)`, `ConnectAsync(nodeId, gameProfile)`, `DisconnectAsync()`, `GetStatus()`

Both interfaces should return typed results with provider ID, node ID, region, protocol, measured metrics, capability flags, expiry, and diagnostic messages. The game adapter must additionally declare supported game regions and TCP/UDP forwarding. Do not mark a node eligible until active probes and the game-relay acceptance tests pass.

## 3. Self-hosting a VPN node (Debian 12/13 or Ubuntu 22.04/24.04)

This is the optional path for an operator who controls a Linux VPS with a public IPv4 address, an open UDP port, and permission from the hosting provider to operate a VPN exit. It creates a **full-tunnel VPN**, not a game-only accelerator.

### Server prerequisites
- A supported Linux distribution and sudo access.
- A public IPv4 address (or correctly configured reachable IPv6).
- One UDP port opened in both the cloud firewall and host firewall (example: 51820/UDP).
- A stable hostname or address and a clear bandwidth/traffic policy.
- Keep SSH access available while changing firewall or forwarding settings.

### Install WireGuard tools

On Debian/Ubuntu:

```bash
sudo apt update
sudo apt install -y wireguard wireguard-tools iptables
```

Enable IPv4 forwarding:

```bash
echo 'net.ipv4.ip_forward=1' | sudo tee /etc/sysctl.d/99-netspeed-wireguard.conf
sudo sysctl --system
```

Find the public network interface before adding NAT rules:

```bash
ip -4 route show default
```

Create server keys and protect them:

```bash
sudo install -d -m 700 /etc/wireguard
umask 077
wg genkey | sudo tee /etc/wireguard/server.key >/dev/null
sudo sh -c 'wg pubkey < /etc/wireguard/server.key > /etc/wireguard/server.pub'
sudo chmod 600 /etc/wireguard/server.key
sudo cat /etc/wireguard/server.pub
```

Create `/etc/wireguard/wg0.conf` using the server private key, the actual public interface name, and a client public key generated on the client. Example template (replace every placeholder; do not copy it unchanged):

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

Protect and start the interface:

```bash
sudo chmod 600 /etc/wireguard/wg0.conf
sudo systemctl enable --now wg-quick@wg0
sudo wg show
sudo systemctl status wg-quick@wg0 --no-pager
```

Open UDP 51820 in the provider firewall and host firewall. Build the client profile with the server public key, endpoint, and a client key pair. For a full-tunnel client, the peer's `AllowedIPs` is typically `0.0.0.0/0, ::/0`; IPv6 forwarding and firewall policy must be configured correctly before routing IPv6. Test DNS, IPv4/IPv6 leak behavior, MTU, reconnect, and route cleanup before daily use.

### Security and operations
- Never share or commit private keys, client configs, API tokens, or preshared keys.
- Use one key per device; revoke a lost device by removing its peer.
- Restrict SSH, patch the host, monitor bandwidth and abuse reports, and configure provider-side traffic limits.
- Do not expose the WireGuard private key in logs or support bundles.
- A VPS provider may suspend an instance for abuse or unexpected traffic; review its acceptable-use policy.

## 4. Self-hosting a game relay is a separate project

A WireGuard server configured above is a VPN exit. It does **not** by itself provide per-game acceleration.

A real game-relay deployment additionally needs:
1. An authorized relay daemon on the server that forwards the target game's TCP and UDP flows to the correct game region.
2. Authentication, per-client isolation, rate limits, session expiry, and operator telemetry.
3. Windows traffic steering that captures only the selected game's packets (including UDP and any relevant child processes) without injecting into or tampering with anti-cheat software.
4. A tested route-cleanup and fail-closed/fallback design.
5. Real-world tests for login, matchmaking, and sustained play, recording latency, jitter, packet loss, throughput, and route stability.

Do not point the game mode at a generic WireGuard full-tunnel endpoint and call it game-only. Until the Windows per-game routing engine and an authorized TCP/UDP relay are implemented and tested, the application must show that game acceleration is unavailable rather than claiming success.

## 5. Acceptance checklist before publishing a node

- [ ] Operator and hosting authorization documented.
- [ ] Node identity, region, protocol, capacity, and expiry available.
- [ ] Authentication and credential revocation tested.
- [ ] TCP and UDP forwarding tested independently.
- [ ] Latency, jitter, packet loss, and throughput measured from the client.
- [ ] Selected-game-only routing verified; unrelated application traffic remains direct.
- [ ] Disconnect, crash recovery, and route cleanup verified.
- [ ] Provider terms, privacy policy, and abuse contact documented.

A node is published as **available** only after all checks relevant to its catalog have passed.
