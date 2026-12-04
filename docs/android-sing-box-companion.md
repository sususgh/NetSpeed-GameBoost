# Android companion integration: sing-box for Android (SFA)

## Decision

Use the upstream SagerNet Android client as the Android-side sing-box runtime. NetSpeed GameBoost remains the Windows desktop controller and profile handoff tool. Do not copy the SFA application into the Windows project or pretend that the Windows app can run Android's `VpnService`.

Upstream:
- Repository: https://github.com/SagerNet/sing-box-for-android
- Documentation: https://sing-box.sagernet.org/installation/clients/sfa/
- Android client is an experimental graphical client for sing-box.
- The upstream project is GPL-3.0-or-later. Its README additionally says derivative apps must not use the original application name or imply association without consent. Any future fork must use a distinct product identity, preserve license/copyright notices, and publish corresponding source as required by GPL.

## Responsibilities

| Component | Responsibility |
|---|---|
| NetSpeed GameBoost (Windows) | Manage user-supplied sing-box profiles, validate JSON structure, expose a time-limited LAN profile handoff, show a pairing QR/deep link, and report whether a phone fetched the profile |
| SFA (Android) | Import and run the sing-box profile, request Android VPN permission, provide TUN/VpnService, per-app include/exclude, connection dashboard and notification traffic rate |
| VPN provider / relay operator | Supply real server endpoints, credentials and authorization. SFA itself does not provide free VPN servers or guarantee an exit node |
| Game relay | Remains a separate product mode. A general sing-box VPN profile is not automatically a game accelerator |

## User flow

1. User installs the official SFA client from its official distribution channel.
2. On the Windows app, user selects a local sing-box JSON profile or a provider-issued sing-box remote profile URL.
3. Windows validates that the file is valid JSON and contains the expected sing-box top-level structure. It must not silently convert a Clash/Mihomo YAML profile into sing-box JSON.
4. User chooses the active LAN/hotspot IPv4 address and starts a short-lived, authenticated profile handoff endpoint.
5. Windows displays a QR code containing the SFA remote-profile import URI:
   `sing-box://import-remote-profile?url=<url-encoded-LAN-profile-URL>#<url-encoded-profile-name>`
6. The Android device must be on the same LAN / Windows hotspot. Scanning the QR opens SFA and imports the remote profile. If Android does not claim the URI, provide a browser-download fallback and let the user import the downloaded JSON in SFA.
7. User reviews the profile, chooses the desired per-app routing options in SFA, grants Android VPN permission, and starts the tunnel.
8. Windows only reports "profile delivered" after an authenticated successful fetch. It must not report "phone VPN connected" unless a supported SFA remote-control/API status handshake is implemented and verified.

## Security requirements for the LAN handoff

- Bind the temporary listener only to the selected LAN interface/address, not all network interfaces.
- Use a cryptographically random bearer token (at least 256 bits); never put the raw sing-box profile or credentials directly in the QR code.
- Serve only the selected profile, with a strict size cap and JSON validation.
- Redact profile contents, subscription URLs, tokens and credentials from logs.
- Require an explicit user action to start sharing; show the listening address, port and expiry.
- Provide an immediate stop/revoke action and stop the listener on application exit.
- Use a short-lived pairing window and rate-limit failed requests.
- Warn that plain HTTP on a trusted local network does not provide transport encryption. Prefer HTTPS with a locally trusted certificate only if certificate provisioning and Android trust behavior can be implemented safely; never disable TLS validation.
- Do not expose the listener to public interfaces or port-forward it to the internet.

## Profile compatibility and node truthfulness

- Supported input for the first implementation: a user-provided sing-box JSON configuration file or HTTPS remote-profile URL.
- Do not infer credentials or synthesize endpoints.
- Do not treat Mihomo YAML as sing-box JSON. A dedicated, tested conversion layer would be required and must preserve semantics; until then, reject it with a clear message.
- The desktop app must not claim that a profile has working nodes until its outbounds have been tested against their actual provider endpoints.
- SFA is the Android runtime; it does not include a VPN provider's servers or subscriptions.

## Remote control (later phase)

The sing-box API service is a gRPC interface. SFA supports remote control of sing-box instances when the remote server exposes a correctly configured API endpoint. This is not the same as the temporary profile handoff server. Do not expose a remote API listener on the LAN until TLS, authentication, origin policy, firewall behavior and lifecycle cleanup have been implemented and tested.

## Build and distribution policy

- Initial integration should interoperate with the official SFA app rather than maintain a fork.
- The Windows release may provide a clearly labeled official SFA download link and a QR profile handoff; it must not bundle or re-sign the upstream APK without a separate license, signing and update strategy.
- If a branded Android companion fork is later requested, it must have a distinct application name, package identity, signing key, privacy policy and GPL-compliant source distribution. It must not claim to be the official SagerNet SFA app.

## Acceptance tests

- Reject invalid JSON, YAML, empty outbounds and oversized files.
- Confirm the QR deep link URL-encodes the local profile URL and profile name correctly.
- Confirm the token cannot be guessed, expires, is revoked on stop, and is never logged.
- Confirm only the chosen LAN/hotspot interface can reach the endpoint.
- Confirm the phone can import the profile into SFA and that SFA validates it.
- Confirm VPN permission denial leaves the app disconnected and reports the actual state.
- Confirm a successful profile download is not mislabeled as an active VPN tunnel.
- Confirm app exit closes the listener and does not leave a port open.
- Test on a real Android device and Windows 10/11 before claiming end-to-end success.
