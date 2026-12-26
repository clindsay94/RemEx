# Security Policy

> Looking for a plain‑English explanation of *how* RemEx is secured — at beginner, intermediate, and full‑technical depth? See [**SECURITY_EXPLAINED.md**](SECURITY_EXPLAINED.md). **This** document is the security *policy*: which versions are supported and how to report a vulnerability.

## Supported Versions

RemEx is a remote access and command execution tool. We take security seriously and support the latest versions with security updates.

| Version | Supported          |
| ------- | ------------------ |
| 4.0.x   | :white_check_mark: |
| 2.0.x - 3.x | :x: (please update to 4.0.x) |
| < 2.0.0 | :x: |

## Reporting a Vulnerability

If you discover a security vulnerability in RemEx, please **do not** open a public GitHub issue. Instead, use GitHub's private vulnerability reporting:

1. Go to the [Security Advisory](https://github.com/clindsay94/RemEx/security/advisories) page
2. Click "Report a vulnerability"
3. Provide a detailed description, steps to reproduce, and potential impact

**What to expect:**
- **Acknowledgment:** Within 48-72 hours
- **Investigation:** We'll assess the severity and scope
- **Timeline:** Critical vulnerabilities will be patched within 30 days; high-severity issues within 60 days
- **Disclosure:** We follow responsible disclosure—vulnerabilities will not be publicly discussed until a patch is available

## Known Security Considerations

### 2.0+ Security Model: TLS + ECDH Pairing

RemEx 2.0+ uses **TLS 1.3 (with TLS 1.2 accepted as fallback) with certificate pinning** and **ECDH NIST P-256 key exchange** for secure device pairing:

- **Transport Encryption:** All WebSocket connections (`/ws`, `/ws/desktop`, `/ws/files`, `/ws/phone-screen`) use `wss://` (TLS 1.3, TLS 1.2 accepted as fallback) with a self-signed **RSA-2048** certificate (SHA-256 signature, 5-year validity) generated on the host's first start
- **Certificate Pinning:** Clients pin the SHA-256 hash of the host's certificate SPKI (SubjectPublicKeyInfo), so after pairing a different machine cannot pose as your PC (see the pairing limit below)
- **Pairing Protocol:** First-time connection requires ECDH NIST P-256 key exchange with a 6-digit PIN displayed on the host (120-second TTL). Protocol v2: the phone proves the PIN before the host sends anything derived from it, and the host proves it back only on success. Every 5th wrong PIN, counted across attempts, discards the PIN and blocks phone-started pairing for 30 s, doubling to 15 min; the limit never stops pairing opened on the PC, and opening it there when none is open resets the count. Over Tailscale the PIN is still relayed to the phone that asks, by design. A device that poses as your PC *while you are pairing* is not stopped, so pair on a network you trust
- **Connections from the PC itself:** only RemEx's own window skips pairing. It proves itself with a random value that stays in the app's memory, so other programs on the PC have to pair like any other device
- **Session Key Derivation:** HKDF-SHA256 derives a 32-byte session key from the shared secret, using the certificate SPKI hash as salt
- **Paired Client Storage:**
  - **Host (`remex.agent`):** `paired_clients.json` holds each paired client's 32-byte reconnect secret. It is written machine-wide under an ACL restricted to **LocalSystem + Administrators** (Windows) or `0600` owner-only (Linux/macOS), so no non-elevated local user can read it.
  - **Android:** each pinned host's SPKI hash is stored in a Jetpack **DataStore**, encrypted with **Tink AES-256-GCM AEAD** under an **Android Keystore**-backed master key. (The deprecated `EncryptedSharedPreferences`/`MasterKey` APIs are intentionally *not* used.)

**TCP Command Port (Port 8338):**

The TCP command port is TLS 1.3 encrypted (TLS 1.2 accepted as fallback; server-only certificate) and **default-deny** (PROTO-1 / RemEx-htt). Because server-only TLS cannot identify the caller, authentication happens at the application layer: every `CommandRequest` must carry a `ClientId` that is registered in the host's paired-client registry (the same registry used by the `/ws` channel). A request with a missing or unknown `ClientId` is rejected with `Unauthorized` and the connection is closed before any power action runs. No first-party client uses 8338 (Android uses `/ws`; the dashboard UI runs in the *same process* as the host, so it needs no network channel at all); external automation scripts must pair first and include their paired `ClientId` on every command. No further proof is asked on this port, so keep that ID private, like a password. See `docs/API_CONTRACTS.md` §4 for the payload.

### 1.x Security Model (Legacy, End-of-Life)

**⚠️ 1.x clients will be rejected by 2.0+ hosts.** The old access-key system has been removed:
- ~~Access keys~~ (removed in 2.0)
- ~~Plaintext WebSocket connections~~ (removed in 2.0)

If you're still running 1.x, upgrade to 4.0 immediately.

### Environment Security

RemEx provides **network-level encryption** out of the box. All communication between the client and host is secured via TLS 1.3 / WSS, protecting against network sniffing on local networks.

**Recommendations:**
- Even with TLS, we recommend using a VPN (e.g., WireGuard or Tailscale) if accessing your host over the public internet.
- Ensure the host machine's firewall is configured to only allow traffic on the RemEx ports (Default: 5005, 8338) from known local devices.
