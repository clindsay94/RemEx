# RemEx API Contracts

Full API documentation for the communication protocols used in RemEx.

---

## 0. Security & Protocol Versioning

### Protocol Version

Every message carries `protocolVersion`. The minimum accepted is `2`, the current version is `3`
(`ProtocolVersionPolicy`), and the phone stamps `2` on the control channel. A `/ws` message below the minimum
(1.x) gets a failed `command_response` and the socket closes. The binary file channel needs `3`.

### Encryption (TLS)

All network communication is encrypted with TLS. The HTTPS/WSS listener accepts TLS 1.2 and 1.3; the TCP
listener uses the operating system's defaults.
- **WebSocket:** Use `wss://`
- **TCP:** Use `SslStream` wrapping the TCP socket
- **HTTP:** Use `https://`

---

## 1. WebSocket Telemetry & Remote Execution (`/ws`)

The WebSocket endpoint provides real-time bidirectional communication. It is primarily used for streaming hardware telemetry and issuing remote commands between the UI client and the host service.

**Endpoint:** `wss://<host>:<port>/ws` (Default port: 5005; if it is taken and cannot be reclaimed from a stale
`Remex.Agent`, the host tries up to 5009). The host advertises itself over mDNS as `_remex._tcp`.

A message may be at most 4 MB. permessage-deflate is on for this socket only, without server context takeover.

### Authentication

A non-loopback connection starts unpaired. Until it pairs or proves its identity, only `ping`, `pairing_request`,
`pairing_complete`, `pairing_pin_request` and `reconnect_proof` are accepted; anything else gets a
`command_response` with `commandSuccess: false` ("Pairing required. ..."). Only the PC's own UI passes this gate
without pairing: a loopback connection carrying the host's in-memory token in the `X-Remex-Local-Ui` header
(RemEx-irbcw). Every other program on the PC is treated like a remote device.

**Reconnect (proof of possession).** When an unpaired connection sends a `clientId` that has a stored reconnect
secret, the host sends `reconnect_challenge` `{ nonce }` (32 random bytes, base64). The client answers
`reconnect_proof` `{ proofHmac, clientId }`, where `proofHmac` = base64 `HMAC-SHA256(secret, nonce)` and the
secret is the pairing `SessionKey`. Success gets `reconnect_result` `{ success: true }`; a failed proof gets no
reply and the connection stays unpaired. A bare `clientId` never authenticates. The secondary sockets
(`/ws/desktop`, `/ws/files`, `/ws/phone-screen`) run the same exchange themselves, with a 10 s limit, and close
with `1008` on failure.

### Envelope: `RemexMessage`

All messages exchanged over the WebSocket use the `RemexMessage` JSON envelope.

| Property | Type | Description |
| :--- | :--- | :--- |
| `type` | `string` | **Required.** Message type discriminator (e.g., `"ping"`, `"telemetry"`, `"command"`). |
| `protocolVersion` | `int` | **Required.** `2` or higher (see section 0). |
| `clientId` | `string?` | Stable client installation identifier. Required for reconnectable paired sessions so the host can bind a later socket to the client that completed PIN pairing. |
| `timestamp` | `long?` | UTC ticks when the message was created, used for latency measurement. |
| `telemetry` | `TelemetryPayload?` | Optional payload attached for telemetry streaming. |
| `commandAction` | `string?` | Command action name (e.g., `"Shutdown"`, `"Lock"`). |
| `commandParameters` | `Dictionary<string, string>?` | Command parameters (e.g., for WoL MAC address). |
| `commandSuccess` | `bool?` | Whether the command succeeded (for response messages). |
| `commandMessage` | `string?` | Response message from command execution. |
| `correlationId` | `string?` | Set by a requester; echoed on the reply. |
| `errorText` | `string?` | Error detail on error messages. |
| `clientCapabilities` | `ClientCapabilities?` | The phone stamps it on every message it sends. |
| `hostCapabilities` | `HostCapabilities?` | Sent in `host_info`. |
| `pairingRequest` | `PairingRequest?` | Payload for the pairing handshake. |
| `pairingResponse` | `PairingResponse?` | Payload for the pairing handshake. |
| `pairingComplete` | `PairingComplete?` | Payload for the pairing handshake. |
| `pairingResult` | `PairingResult?` | The host's proof of the PIN, on the v2 success reply only. |
| `fileTransferStart` | `FileTransferStart?` | Payload for file transfer initiation. |
| `fileTransferChunk` | `FileTransferChunk?` | Payload for file transfer data. |
| `fileTransferEnd` | `FileTransferEnd?` | Payload for file transfer completion. |
| `fileBrowseRequest` | `FileBrowseRequest?` | Request to browse remote files. |
| `fileBrowseResponse` | `FileBrowseResponse?` | Response with remote file list. |

The other payload slots are listed with their message types below and in sections 3 and 8 to 13. All names are
camelCase. The source of truth is `remex.core/Messages/RemexMessage.cs`.


### Message Types

| Area | Types (→ is phone to PC, ← is PC to phone) | Envelope slots |
| :--- | :--- | :--- |
| Keepalive, telemetry | → `ping`, ← `pong`; ← `telemetry`; → `telemetry_pause`, `telemetry_resume`; ← `host_info` | `timestamp`, `telemetry`, `hostCapabilities` |
| Commands | → `command`, ← `command_response` | `commandAction`, `commandParameters`, `commandSuccess`, `commandMessage` |
| Launcher | → `launcher_sync_request`, `launcher_add`, `launcher_remove`; both ways `launcher_sync` | `launcherEntries`, `launcherEntry` |
| Processes | → `process_list_request`, ← `process_list_sync` | `processList`, `processListSlim` |
| Pairing | → `pairing_request`, `pairing_complete`, `pairing_pin_request`, `reconnect_proof`; ← `pairing_response`, `pairing_complete`, `pairing_error`, `pairing_pin_response`, `reconnect_challenge`, `reconnect_result` | `pairingRequest`, `pairingResponse`, `pairingComplete`, `pairingResult`, `pairingErrorInfo`, `pairingPin`, `reconnectChallenge`, `reconnectProof`, `reconnectResult` |
| Input | → `desktop_input` (also accepted on `/ws/desktop`) | `inputEvent` |
| Clipboard | → `clipboard_push`, ← `clipboard_push_result`; → `clipboard_request`, ← `clipboard_content` | `clipboardPush`, `clipboardPushResult`, `clipboardContent` |
| Media | ← `media_state`; → `media_artwork_request`, ← `media_artwork`; → `media_seek` | `mediaState`, `mediaArtworkRequest`, `mediaArtwork`, `mediaSeek` |
| Theme | → `theme_sync` | `themeSync` |
| Files | section 3 | `file*` |
| Routines, Home pins, diagnostics, alerts, peek, phone screen | sections 8 to 13 | see each section |

A slot is the camelCase form of its type unless the table or section says otherwise.

## 2. Pairing Protocol (Handshake)

An ECDH (NIST P-256) key exchange with a 6-digit PIN out-of-band binding. This is pairing protocol
v2 (RemEx-i9r99, PC 4.0): the phone proves the PIN first, and the PC proves it back only once the
phone's proof is correct, so nothing an unpaired peer receives lets it test PIN guesses offline. The
one exception is deliberate: `pairing_pin_request` still hands the PIN to a peer when both socket ends
are Tailscale addresses, for any session (`docs/REGRESSION-GUARDS.md`, TransportTrust).
`SessionKey` = HKDF-SHA256(ECDH secret, salt = certificate SPKI hash, info `remex-pair-v1`), unchanged
from v1; it becomes the reconnect secret.

1. **Client → Host:** `pairing_request` with `clientPublicKey`, `clientName`, `clientVersion`, `clientId` and
   `pairingVersion: 2`.
   - A request whose `pairingVersion` is not 2 (an absent field reads as 0) gets `pairing_error`, then a
     `pairing_response` with no payload, and the host closes the socket. It never opens or changes a
     session, so a pairing opened on the PC survives it. The bare `pairing_response` is what makes a
     released client's start loop stop waiting.
   - While wrong PINs have phone-opened pairing blocked, a request that would open a new session gets
     `pairing_error` with the same text and opens nothing, and the socket stays open. To a v2 request this
     refusal adds `pairingErrorInfo: { "code": "blocked", "retryAfterSeconds": 1..900 }`, the whole seconds left
     rounded up. A non-v2 request never gets it.
2. **Host → Client:** `pairing_response` with `hostPublicKey`, `hostId`, `hostName`,
   `certificateSpkiHash`, `supportsPinAutoFetch` and `pairingVersion: 2`. No `pinHmac`.
   - Host displays the 6-digit PIN to the user.
3. **Client → Host:** `pairing_complete` with `clientPinHmac` and the same `clientId`.
   - `clientPinHmac` is `HMAC-SHA256(SessionKey, "ack:" + PIN)`.
   - The host checks it only when this connection's own `pairing_request` was answered for the active
     session; otherwise the reply is the generic `pairing_error` and nothing is counted.
4. **Host → Client:** on a correct proof, `pairing_complete` with `commandSuccess: true` and
   `pairingResult.hostProof` = `HMAC-SHA256(SessionKey, "remex-pair-v2-host:" + PIN)`. On a wrong one,
   `pairing_error` ("PIN verification failed. Please try again."). The two labels keep either proof from
   standing in for the other; both sides compare in constant time.
   - The client keeps nothing the answering device sent (trust, reconnect secret, the response's certificate
     hash) until the host proof matches. A scanned QR code's certificate hash is stored on scan: it comes from
     the PC's screen, not from the peer.
   - Every 5th wrong proof, counted across sessions, cancels the session and blocks phone-opened pairing for
     30 s, doubling per strike to 15 min. A correct proof, or the PC user creating a session, resets it.
     The wrong proof that starts a block carries the same `pairingErrorInfo` with the full block length. It
     reveals only that a block is active and when it ends: never the wrong-PIN count, the strike or anything
     about the session. Every other reply (wrong proofs 1 to 4, an uncounted proof, the error path) has no
     `pairingErrorInfo`, and a client must treat a `pairing_error` without it, with an unknown `code`, or with
     `retryAfterSeconds` below 1 exactly as before.

**Older hosts.** A `pairing_response` without `pairingVersion: 2` is the v1 shape: it carries
`pinHmac` = `HMAC-SHA256(SessionKey, PIN)`, and the client verifies it before sending its own proof, as
before. An updated phone therefore still pairs with a PC that has not updated; an older phone cannot pair
afresh with an updated PC, though it keeps reconnecting.

Once paired, the client pins the `certificateSpkiHash` and uses it to validate the host in future TLS handshakes. The client must also keep sending the same top-level `clientId` on subsequent WebSocket messages so the host can recognize a fresh session socket as belonging to the paired client.

---

## 3. Remote File Transfer Protocol

### Shared Roots
The host defines "Shared Roots" (e.g., "Downloads", "Documents"). Clients browse and transfer files relative to these roots.

### Binary transfers (protocol 3, `/ws/files`)

**Endpoint:** `wss://<host>:<port>/ws/files?clientId=<id>&protocolVersion=3`. A non-loopback caller needs a paired
`clientId` (401 if blank, 403 if unpaired) and must pass the reconnect proof. A supplied `protocolVersion` below 3
is refused with 400. The PC's own UI (loopback plus token) skips the proof but may not claim a paired `clientId` (403).

The control messages stay on `/ws`: `file_transfer_offer` (`transferId`, `mode` = `download`, `upload` or `push`,
`sourcePath?`, `destRoot?`, `destRelativePath?`, `fileName`, `size`, `resumeRequested`), `file_transfer_ready`,
`file_transfer_complete`, `file_transfer_result` and `file_transfer_control` (`pause`, `resume`, `cancel`).

Each binary message on `/ws/files` is `[int32 little-endian header length][JSON header][payload]`, header
`{ kind, transferId, offset, length, final, committedOffset?, error? }` with `kind` `data`, `ack` or `error`.
Data payloads are 256 KiB, the receiver acks every 4 MiB, and a sender holds at most 8 MiB unacked
(`FileTransferLimits`).

Related `/ws` pairs: `file_roots_request`/`_response`, `file_browse_*`, `file_volumes_*`, `file_search_*`,
`file_manifest_*`, `file_metadata_*`, `file_thumbnail_*`, `file_read_range_*`, `file_hash_*`, `file_manage_*`,
`file_root_manage_*`, `file_consent_request`/`_response` (the PC asks the phone) and `file_push_offer`/`_response`.

The two flows below are the legacy protocol 2 path (base64 chunks on `/ws`), still accepted.

### Message Flow (Download)
1. **Client → Host:** `file_browse_request` to locate the file.
2. **Client → Host:** `file_transfer_start` with `direction="download"`.
3. **Host → Client:** `file_transfer_chunk` messages until the file is exhausted.
4. **Host → Client:** `file_transfer_end` with the full file SHA-256 hash.
5. **Client:** Verifies the received chunks against the hash.

### Message Flow (Upload)
1. **Client → Host:** `file_transfer_start` with `direction="upload"` and total file hash.
2. **Client → Host:** `file_transfer_chunk` messages.
3. **Host:** Updates `file_transfer_progress` periodically.
4. **Client → Host:** `file_transfer_end` signal.
5. **Host:** Verifies the received file hash and responds with success/failure.

### Folder Manifest Paging (`file_manifest_request` / `file_manifest_response`)
A folder download first lists the folder's subtree in pages. Each entry's `relativePath` is
**root-relative** (it includes the requested folder's own path, e.g. `Photos/2026/a.jpg` for a request
on `Photos`), so it can be fed straight into a download request. Order is ordinal by name, pre-order,
with directories emitted in their own right.

`nextCursor` is opaque to the requester, which echoes it back unchanged with the same root and folder.
Both hosts (the PC's `FileTransferService` and the phone's `FileHostHandler`) format and read it the
same way, so the meaning is fixed:
- Format: `{entriesEmittedSoFar}|{lastPath}`, with the count in invariant-culture digits.
- `lastPath` is the **root-relative** path of the last entry on the page, base prefix included (the
  same string as that entry's `relativePath`). The host strips `{folder}/` before resuming the walk.
- A cursor that is malformed, or whose path does not lie under the requested folder, restarts the
  listing from the first page (with totals) rather than failing.
- `nextCursor` is absent on the last page and when the listing was truncated at the total-entry cap.

### Live preview: range reads (`file_read_range_request` / `file_read_range_response`, 2026-10-08)
Up to 1 MiB (`FileTransferLimits.ReadRangeMaxBytes`) of one file, answered on the control channel in base64 so
the reply stays well under the 4 MB message limit. Capability-flagged by `fileCapabilities.readRange`.

```jsonc
// requester → host
{ "requestId": "…", "rootId": "…", "relativePath": "Logs/app.log",
  "offset": 0, "length": 1048576,   // 1 … 1 MiB
  "fromEnd": false }                // true: the LAST `length` bytes (live tail)
// host → requester
{ "requestId": "…", "offset": 0, "dataBase64": "…", "fileSize": 52344,
  "modifiedUtc": 1759900000000, "eof": true, "errorMessage": null }
```

- Resolved exactly as a download's source is (PC: `ResolvePath` / a consented volume; phone: `facade.resolve`).
  A directory, a missing file, an unshared root, a negative offset or a length outside 1 … 1 MiB is answered with
  an `errorMessage`, never silence.
- An offset at or past the end returns empty `dataBase64` with `eof: true`, not an error: a tail that polls after a
  truncation sees "nothing new", and `fileSize` going down tells it to start over.
- The PC opens with `FileShare.ReadWrite | Delete`, so a log another program is still writing can be tailed.
- The phone answers off its control-message collector and seeks with the provider's file descriptor when it can.
  A provider that reports size 0 gets `fileSize` = at least what was read.
- Preview limits shared by both clients: text 2 MiB from the start, or the last 256 KiB when tailing (polled every
  2 s while visible); images up to 40 MiB, fetched in 1 MiB reads.

`file_hash_request` (existing) is now also answered by the phone (`fileCapabilities.hash`). The wire stays Base64;
screens show lowercase hex (`HashFormat`, C# and Kotlin twins sharing one set of test vectors).

### The PC browsing a paired phone (relay, RemEx-xt0af)
The PC's own File Transfer screen can browse a paired phone. **The connection direction does not
change**: the phone dials `/ws` and `/ws/files` as always, and the PC opens no socket to it. What is
new is that the host (`PhoneFileRelay`) sends a fixed set of **existing** request types DOWN a paired
phone's live, authenticated `/ws` session, and the phone's file host (`FileHostHandler.kt`) answers
them exactly as it would answer any peer. No message type was added.

**Relayed requests (host → phone), and nothing else:** `file_roots_request`, `file_browse_request`,
`file_volumes_request`, `file_search_request`, `file_manifest_request`, `file_metadata_request`,
`file_thumbnail_request`, (2026-10-08) `file_read_range_request` and `file_hash_request`, and (RemEx-fgmne)
`file_manage_request`. Root management (`file_root_manage_request`: which folders the phone shares is only ever
the phone's decision) and the legacy v2 transfer are refused by the relay before they reach the wire.

Rules the host enforces, each pinned by `PhoneFileRelayTests`:
- The target must be **paired** (`PairedClientRegistry`) **and connected** on a session that proved its
  identity; otherwise the PC side gets `PhoneNotConnectedException`.
- A relayed request carries **no `clientId`** (it is nulled on the way out).
- A reply (`file_*_response` of the ten types above) is accepted only from a session with
  `identityProven && !isLoopback`, only for a request this host sent to **that same client id**, and is
  delivered only to the relay connection that asked. Unrequested replies are dropped; nothing is
  broadcast. Loopback can never answer for a phone (RemEx-4215).
- A phone that disconnects, or does not answer within the relay timeout, gets every pending request
  completed with a failure reply (the reply type's `errorMessage`), so nothing hangs.

**Transfers.** A PC-started download from the phone is an ordinary `file_transfer_offer` with
`mode: "download"` sent to the phone (`destRoot` = the phone's root id, `destRelativePath` = the
source FOLDER, `fileName` = the file); the phone answers `file_transfer_ready`, streams data frames on
its own `/ws/files`, drains, and sends `file_transfer_complete`; the host verifies, lands the file in
the folder the person picked, and answers `file_transfer_result`. A PC-started upload is a
`file_transfer_offer` with `mode: "upload"` into a folder the phone shares for writing (the share is the
consent, so the phone raises no prompt); the host streams, drains, sends `file_transfer_complete`, and
waits for the phone's `file_transfer_result`. Verdicts are accepted only from the phone the transfer was
started with. PC-started pulls are not resumable and are not written to `transfer_queue.json`.

**Consent** is the phone's own **Access from your PC** settings: the shared folders, plus whole-device
browsing only while that switch is on. The phone resolves a root id only if it is one of those right now
(`SharedPathPolicy`), and refuses `.`/`..` path names.

**Changing files on the phone (RemEx-fgmne).** `file_manage_request` (`delete`, `rename`, `move`, `copy`,
`mkdir`) is relayed only under two further conditions, both about the person's second switch on the phone,
**Let your PC change files** (off by default, under Access from your PC):
- *The capability.* The phone reports the switch in its roots reply: `fileCapabilities.pcChanges` (boolean,
  additive, default false). A phone that predates the switch never sends it, which reads as "no". The PC's
  relay remembers it per connection from the phone's own proven roots reply (a loopback or unproven reply
  never updates it) and refuses `file_manage_request` with `PhoneChangesNotAllowedException` until it is true.
  The roots reply also zeroes `canRename`/`canMove`/`canDelete` on every root while the switch is off, so the
  buttons stay hidden. The PC re-reads it on every roots reload (the screen's Reload shared folders button).
- *The phone says no again.* The phone re-reads the switch on EVERY request, before it resolves anything, and
  answers with `success: false` and a plain `errorMessage` when it is off. A read-only share, a root that is not
  shared, a path with `..`, a backslash, a NUL or an empty segment, a name over 255 characters or containing a
  separator, and any attempt to delete, rename, move or copy the shared folder itself are refused the same way
  (the shared folder can still be given a new sub-folder). Manage requests are refused on the whole-device
  (full-browse) volume: only folders the person shared by name are writable from the PC. A copy or move onto
  the source itself, or onto a folder, is refused; a replace copies to a temporary sibling and swaps it in
  only after it fully landed, and copies run in the background so they never hold up other requests. The
  phone's refusal text is fixed plain English and never carries a path or provider error.
- *The PC checks first too.* Before the wire the relay validates the operation (one of the five), the root id,
  every new name (`FilePathValidation.IsValidRemoteName`: at most 255 UTF-8 bytes, no separator, no control
  character, no Unicode format character such as U+202E or U+200B) and every path
  (`IsValidRemoteRelativePath`): the same rules the phone applies. Copy and move are not subject to the 90-second request timeout: they stream the
  whole file on the phone before it answers, so they wait up to 30 minutes.

**Reading a phone's files: live preview and hashing (2026-10-08 redesign).** `file_read_range_request` and
`file_hash_request` are relayed READ-ONLY. They need nothing from *Let your PC change files*; the phone resolves
them through the same `facade.resolve` (and so the same `SharedPathPolicy` check against the folders shared right
now) as a browse, on every request. Before the wire the relay checks the root id, the path
(`IsValidRemoteRelativePath`, and never the shared folder itself) and, for a range read, the numbers
(`FileReadRangeValidation`). A hash waits up to 30 minutes (the phone hashes the whole file first); a range read
keeps the 90-second backstop. The phone advertises both with `fileCapabilities.readRange` / `hash` (additive,
default false); a PC hides preview and Compute SHA-256 for a phone that does not.

**Folder upload to a phone** is not a new request either: the PC makes each folder with `mkdir`
(`relativePath` = the parent, `newName` = the folder, shallowest first, a folder that already exists is fine),
then uploads each file as an ordinary `file_transfer_offer` with `mode: "upload"` into that folder. It is offered
only while the phone allows changes.

---

## 4. TCP Command Ingress (External Network Listener)

The external TCP listener is encrypted via TLS (server-only certificate) and is **default-deny**: it
authenticates every command against the paired-client registry (PROTO-1 / RemEx-htt).

**Endpoint:** TCP Socket on Port `8338` (Configurable via `Remex:CommandPort`; up to 5 consecutive ports are
tried if it is in use)

⚠️ **Security Warning:** Because the 8338 channel uses server-only TLS, the transport cannot identify the
caller. Authentication is therefore performed at the application layer: every `CommandRequest` **must**
carry a `clientId` that has completed pairing over `/ws` and is present in the host's paired-client
registry. A request with a missing or unrecognized `clientId` is rejected with an `Unauthorized`
`CommandResponse` and the connection is closed — **no power action is executed**. External automation
scripts that drove 8338 before 2.0 must be updated to pair first and then include their paired `clientId`
on every command; an unauthenticated sender no longer works.

### Request Payload: `CommandRequest`

**The request may not exceed 64 KB.** The host reads the length prefix, refuses anything larger, and
closes the connection *without sending a `CommandResponse`* — so an over-framed request looks like a
bare disconnect rather than an error, and that is worth knowing before debugging one. The limit exists
because the buffer is allocated from the declared length before the sender has been authenticated
(RemEx-ga503). It is far above anything this port dispatches: the widest command here is `WAKEONLAN`
with its MAC, broadcast address, port and delay.

Each message, both ways, is a 4-byte big-endian length followed by UTF-8 JSON. One request per connection. Field
names are camelCase and case-sensitive:

```json
{
  "action": "string",
  "parameters": {
    "Key": "Value"
  },
  "clientId": "<paired-client-id>"
}
```

The reply is `{ "success": bool, "message": "string", "errorDetails": "string?" }`.

> **Note:** No first-party RemEx client uses the 8338 channel — the Android app connects over `/ws`
> (port 5005) and the dashboard UI runs *in the same process* as the host (so it uses no network
> channel at all). Port 8338 exists solely for third-party/external script ingress, which is why the
> `clientId` requirement is a documentation and integration concern rather than a coordinated client
> release.

---

## 5. Local IPC — removed in 2.0

RemEx 2.0 merged the dashboard UI and the host into a **single process**. The former
`RemExLocalIPC` / `RemExHostControl` named pipes and the `LocalIpcServerService` are **gone** — the
UI now resolves host services in-process through dependency injection (`EmbeddedHostServiceLocator`).
There is no local IPC socket or pipe left to document, secure, or connect to. (See CHANGELOG entry
for RemEx-aep.)

---

## 6. WebSocket Remote Desktop (`/ws/desktop`)

**Endpoint:** `wss://<host>:<port>/ws/desktop?clientId=<id>` (Default port: 5005). `protocolVersion` is an
optional query parameter; a supplied value below 2 is refused with 400.

A non-loopback caller needs a paired `clientId` (401 if blank, 403 if unpaired) and must pass the reconnect proof
(section 1). The PC's own UI (loopback plus token) skips the proof but may not claim a paired `clientId`. A newer connection for the same
`clientId` replaces the older one, and a phone the PC user has just stopped is refused for a minute.

Text messages are `RemexMessage` JSON:

- Client → host: `desktop_display_query`, `desktop_start`, `desktop_stop`, `desktop_config`, `desktop_input`,
  `desktop_pointer_batch`, `desktop_target_switch`, `desktop_window_query`, `desktop_window_action`,
  `desktop_keyframe_request`, `desktop_input_permission_retry`.
- Host → client: `desktop_display_list` (`desktopDisplayCatalog`), `desktop_stream_descriptor`, `desktop_meta`,
  `desktop_error`, `desktop_cursor_state`, `desktop_cursor_shape`, `desktop_window_result`.

### Video Streaming Pipeline

| Mode | Description | Used when |
| :--- | :--- | :--- |
| **H.264** | Host encodes with NVENC / QSV / AMF (Windows) or VAAPI / libx264 (Linux). Android decodes with `MediaCodec` onto a `SurfaceView`. | Negotiated, and FFmpeg has a working encoder |
| **MJPEG** | JPEG frame stream. The baseline. | Otherwise |

#### Frame Packet Format (both modes)

Each binary message is one H.264 access unit (Annex B) or one JPEG. A client that sets
`desktopConfig.clientCapabilities.supportsFrameEnvelope` gets a 28-byte little-endian header first
(`DesktopFrameEnvelope`); otherwise the message is
the bare frame.

| Bytes | Field | Value |
| :--- | :--- | :--- |
| 0 to 3 | magic | `RDXF` |
| 4 | version | `1` |
| 5 | codec | `0` = MJPEG, `1` = H.264 |
| 6 | flags | bit 0 = keyframe |
| 7 | reserved | `0` |
| 8 to 15 | `streamSerial` | `int64` |
| 16 to 23 | `sequence` | `int64` |
| 24 to 27 | `payloadLength` | `int32` |

Cursor shapes may also arrive as binary messages starting `RDXC` (`DesktopCursorBinaryEnvelope`).

#### Pointer / Input Events

`desktop_input` carries one `inputEvent`: `{ eventType, x?, y?, button?, keyCode?, text?, deltaX?, deltaY? }`,
with `eventType` `mouseMove`, `mouseDown`, `mouseUp`, `mouseClick`, `mouseScroll`, `keyDown`, `keyUp` or
`typeText`.

`desktop_pointer_batch` carries `desktopPointerBatch` `{ streamMappingId?, samples: [...] }` for touch and pen.
Each sample has `timestamp`, `pointerId`, `deviceKind`, `toolKind`, `phase`, `logicalX`, `logicalY`, `dx`, `dy`,
`pressure`, `buttonMask` and optional `hoverDistance`, `tiltX`, `tiltY`, `orientation`, `coalescedHistory`
(`DesktopPointerSample.cs`; the three enums travel as their C# names).

---

## 7. REST / Minimal APIs

**Endpoint:** `https://<host>:<port>/` (Default port: 5005)

Both routes are unauthenticated. The only other routes are the WebSockets: `/ws`, `/ws/desktop`, `/ws/files` and
`/ws/phone-screen`.

### Health Check (`/`)
- **Method:** `GET`
- **Response:**
  ```json
  {
    "service": "Remex.Agent",
    "status": "running"
  }
  ```

### Pairing QR (`/pairing-qr`)
- **Method:** `GET`
- **Description:** Returns a JSON payload for the Android app to scan.
- **Response:**
  ```json
  {
    "host": "0.0.0.0",
    "port": 5005,
    "hostId": "string",
    "spkiHashBase64": "string (base64)"
  }
  ```
  `host` is a placeholder; the client substitutes the address it reached.

---

## 8. Routines (3.0)

A routine is one trigger followed by ordered steps. The phone is the only editor. Routines whose trigger
happens on the PC (`pc.idle`, `pc.session`, `pc.sensor`) are synced to that PC and run there; routines
whose trigger happens on the phone run on the phone and ask the PC to carry out the steps that need it.
Design: `docs/specs/2026-09-26-routines-design.md` §7. Payload records: `remex.core/Messages/Routines/RoutinePayloads.cs`.

**Transport.** Every routine message is a `RemexMessage` on the existing authenticated `/ws` channel.
`protocolVersion` stays `2`; the feature is additive and advertised through capabilities. **Nothing about
routines is handled on the TCP 8338 listener** (section 4), which stays power-verbs-only.

**Gating.** Each phone-to-host type is pairing-gated like `theme_sync` and scoped to the identity the
connection *proved*: the owner of a sync, run, cancel or ack is the connection's own `clientId`, never a
payload field. A connection with no proven identity (loopback) is ignored and logged. The handlers run
detached from the socket reader and never throw into it; a bad payload is answered or ignored, never a
closed socket.

**Capabilities.**

| Record | Field | Type | Meaning |
| :--- | :--- | :--- | :--- |
| `HostCapabilities` | `supportsRoutines` | `bool` | The PC understands the messages below. Absent: the phone sends none, and a phone-run step that needs the PC fails `pc_too_old` (it never falls back to `command`, which would skip the countdown) |
| | `routineSchemaVersion` | `int` | Highest routine schema the PC validates. `0` = none |
| | `routinePowerVerbs` | `string[]` | Power verbs this PC can run. Never `WAKEONLAN` |
| `ClientCapabilities` | `supportsRoutines` | `bool` | The PC never sends a `routine_*` message to, or queues one for, a client without it. An older phone's router would drop them silently |
| | `routineSchemaVersion` | `int` | Phone's schema. `0` = none |

**Envelope slots.** One optional property per type, all camelCase:

| `type` | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- |
| `routines_sync` | phone → host | `routinesSync` | `RoutinesSyncPayload` |
| `routine_sync_result` | host → phone | `routineSyncResult` | `RoutineSyncResultPayload` |
| `routine_step_request` | phone → host | `routineStepRequest` | `RoutineStepRequestPayload` |
| `routine_step_result` | host → phone | `routineStepResult` | `RoutineStepResultPayload` |
| `routine_notify` | host → phone | `routineNotify` | `RoutineNotifyPayload` |
| `routine_notify_ack` | phone → host | `routineNotifyAck` | `RoutineNotifyAckPayload` |
| `routine_run_report` | host → phone | `routineRunReport` | `RoutineRunReportPayload` |
| `routine_cancel` | phone → host | `routineCancel` | `RoutineCancelPayload` |
| `routine_run_request` | phone → host | `routineRunRequest` | `RoutineRunRequestPayload` |

Every host → phone type starts with `routine_`. The Android native router forwards that whole prefix to
Kotlin in one place (`REGRESSION-GUARDS.md`, "Wire protocol and native message routing"); a new host →
phone routine type must keep the prefix or it is dropped without a trace.

Every payload field is optional at the JSON layer. Lists skip null elements, and a routine or step with
an unknown `type` is kept as a malformed entry that gets its own rejection instead of failing the whole
message.

### `routines_sync` (phone → host)

The phone's **full** set of PC-run routines for this PC, not a delta. Sent after the connection is
authenticated and `host_info` shows `supportsRoutines`, after every edit that changes this PC's set or
the pause flag, and as the forget flush when the phone forgets this PC.

| Property | Type | Description |
| :--- | :--- | :--- |
| `schemaVersion` | `int` | Phone's routine schema version |
| `revision` | `long` | Phone's monotonic revision for this PC, starting at 1 |
| `paused` | `bool` | Phone-side Pause all for this PC. The PC shows "Paused from <phone>" |
| `routines` | `Routine[]` | The full PC-run set for this PC, 0 to 16 routines (spec §6.6 for the shape) |
| `runCursor` | `long` | Highest host run `seq` the phone has stored. `0` = none |
| `forget` | `bool` | `true` only in the forget flush: the PC deletes this owner's routines, history and queued messages |
| `sentAtUnixMs` | `long` | Display only |

Host processing, in this order:

1. **Size.** Over 64 KB serialized: `payload_too_large`, answered at once.
2. **Start-up.** A sync that arrives before the PC has loaded its store and probed its idle and session
   sources waits up to 10 s, then is answered `rate_limited` with nothing applied. The phone retries.
3. **Coalescing.** At most one sync per 2 s per phone is processed; a newer sync from the same phone
   replaces a waiting one, and the replaced one gets no reply.
4. **Block.** The PC user blocked this phone: `blocked_by_pc`.
5. **Schema.** `schemaVersion` newer than the PC's: `schema_too_new`.
6. **Forget.** Deletes the owner's state and answers `ok` with `storedRevision = 0` and no results.
7. **Revision.** Lower than stored: `stale_revision` (with `storedRevision`, so the phone can jump past it
   and resend). Equal with the same content hash: the stored result again. Equal with different
   content: `revision_conflict`.
8. **Validation.** Each routine is revalidated with the shared validator plus PC checks: the trigger is
   `pc.*`, `hostIdentity` is this PC, verbs are in `routinePowerVerbs`, apps are in the launcher
   allowlist, and the idle or session source exists. A rejected routine is **not stored, and any earlier
   version of it is removed**, so the PC never runs a definition the phone no longer holds.
9. **Save.** Atomic, before the reply. A failed save answers `internal_error` and keeps the old set.
10. **Reply**, then, after an `ok` or `partial`, the unseen history as `routine_run_report` pages
    (from `runCursor`), then any queued `routine_notify` messages.

### `routine_sync_result` (host → phone)

| Property | Type | Description |
| :--- | :--- | :--- |
| `revision` | `long` | Echo of the request's revision (equals `storedRevision` when unsolicited) |
| `storedRevision` | `long` | Revision the PC now holds for this owner |
| `status` | `string` | `ok`, `partial`, `stale_revision`, `revision_conflict`, `schema_too_new`, `payload_too_large`, `blocked_by_pc`, `rate_limited`, `internal_error` |
| `results` | `{routineId, accepted, reasonCode, detail?}[]` | One per routine in the request, for `ok` and `partial` only |
| `hostPaused` | `bool` | PC-side Pause all (all owners) |
| `ownerPaused` | `bool` | This phone's `paused`, as the PC applied it |
| `unsolicited` | `bool` | Sent without a request because PC-side state changed: a routine switched off or on at the PC, the phone blocked or unblocked, PC Pause all |
| `pcDisabled` | `string[]` | Routine ids the PC user switched off. The phone never clears these; only the PC can |
| `ownerSuspended` | `string?` | `owner_absent` when the set is suspended because the phone has not connected for 30 days |
| `idleSource` | `string?` | Idle source in use (for example `win32.lastinput`), or null when idle triggers are unavailable |
| `sessionSource` | `string?` | Lock/unlock source in use (for example `win32.wts`), or null |
| `sensorTrigger` | `bool` | Sensor triggers are available on this PC |

### `routine_step_request` (phone → host)

One PC step of a **phone-run** routine.

| Property | Type | Description |
| :--- | :--- | :--- |
| `runId` | `string` | UUID of the phone's run |
| `routineId` | `string` | Routine id |
| `routineName` | `string` | Up to 40 characters, for the countdown and messages on the PC |
| `triggerType` | `string` | Trigger of the run |
| `stepIndex` | `int` | 0 to 11 |
| `step` | `RoutineStep` | `power`, `launchApp`, `media`, or `notify` with `target = pc` |
| `testRun` | `bool` | In-app Test. A destructive verb is never issued: the countdown runs and the result is `simulated` |
| `source` | `string` | Run source, for history only (for example `manual.app`, `nfc.tap`, `home.arrive`) |

The PC revalidates the step against the current validator, launcher allowlist and verb table. Every
destructive verb (`SHUTDOWN`, `FORCESHUTDOWN`, `RESTART`, `FORCERESTART`, `RESTARTTOUEFI`, `SIGNOUT`,
`SLEEP`, `HIBERNATE`) counts down 15 s on the PC first; `LOCK` and `MONITOROFF` never do. **No field of
this message can skip the countdown.** Requests are idempotent on `(clientId, runId, stepIndex)` for
10 minutes: a resend gets the cached result, or `in_progress` while the first is still running. New
requests are limited to 60 per minute per phone (`rate_limited`). The step runs on no connection
token, so a phone that drops during a countdown has not cancelled it; it learns the outcome by
resending.

### `routine_step_result` (host → phone)

| Property | Type | Description |
| :--- | :--- | :--- |
| `runId`, `stepIndex` | `string`, `int` | Correlation |
| `outcome` | `string` | `succeeded`, `failed`, `cancelled`, `simulated`, `in_progress` |
| `reasonCode` | `string` | Reason code (spec §10.1); `ok` on success |
| `countdownShown` | `bool` | The PC countdown was actually on screen |
| `cancelledBy` | `string?` | `pc`, `phone` or `pause` |
| `detail` | `string?` | Up to 120 characters, English, already redacted. The phone shows its own localized reason |

For a destructive verb the PC sends `succeeded` **immediately before** issuing it, because the socket
dies with the machine. `succeeded` means "issued after the countdown".

### `routine_notify` (host → phone) and `routine_notify_ack` (phone → host)

| Property (`routine_notify`) | Type | Description |
| :--- | :--- | :--- |
| `notifyId` | `string` | UUID. The phone ignores ids it has already shown |
| `kind` | `string` | `step` (a `notify` step aimed at the phone) or `countdown` (heads-up that a PC-run routine is counting down) |
| `routineId`, `routineName`, `runId` | `string` | Correlation and display |
| `title`, `body` | `string` | Text the phone authored, echoed back. Up to 40 and 160 characters |
| `countdownEndsAtUnixMs` | `long?` | `countdown` only. The phone offers Cancel, which sends `routine_cancel` |
| `queuedAtUnixMs`, `expiresAtUnixMs` | `long` | Expiry is one hour after queueing |

`routine_notify_ack` is `{ "notifyIds": ["..."] }`. Delivery is at least once: live when the owner is
connected, otherwise held on the PC (at most 20 per phone, oldest dropped, each expiring after an
hour). A held message is removed only by an ack from its owner or by expiry, and an ack for another
phone's id matches nothing. A `countdown` notify is never queued. Every notify is also shown on the PC.

### `routine_run_report` (host → phone)

| Property | Type | Description |
| :--- | :--- | :--- |
| `runs` | `RoutineRun[]` | This owner's PC runs with `seq > runCursor`, oldest first, at most 50 per message |
| `more` | `bool` | More pages follow |
| `live` | `bool` | An in-progress update of one running PC run (step started or finished, countdown started or cancelled). The phone upserts by `runId` and does not advance its cursor |

Sent after a successful sync, when a PC run ends while its owner is connected, and live at every step
transition. `seq` is the record's last-modified sequence, so a record that changes after it ended is
sent again with a new `seq`.

### `routine_cancel` (phone → host)

`{ "runId": "...", "reason": "user" | "pause" }`. Acts only on runs owned by the sender; anything else is
ignored and logged. The PC first looks for a running PC-run routine with that `runId` (stopped before
its next step, countdown included); otherwise it cancels the phone run's step countdown
(`cancelled_on_phone`).

### `routine_run_request` (phone → host)

Runs or tests one of the sender's **stored** PC-run routines now.

| Property | Type | Description |
| :--- | :--- | :--- |
| `runId` | `string` | UUID chosen by the phone. A request without a valid UUID or `routineId` is ignored |
| `routineId` | `string` | One of the sender's stored PC-run routine ids |
| `testRun` | `bool` | Non-destructive steps run for real, destructive ones are simulated |
| `source` | `string` | Informational. The PC records every run request as `manual.app` |

The PC runs its own stored, revalidated copy; this message cannot carry a definition. A `runId` that
belongs to another phone is refused; a repeat of one of the sender's own ids within 10 minutes gets the
existing run's record instead of a second run. The answer is a live `routine_run_report` of the new run,
or of a skipped record with a reason (`routine_not_found`, `pc_not_paired`, `blocked_by_pc`,
`disabled_on_pc`, `invalid_field`, `already_running`, `rate_limited`; `rate_limited` is also the
not-stored answer to a request that arrived before start-up finished). Pause all, the phone's own
switch-off and owner-absent suspension do not refuse it: those stop automatic starts only, and a run
request is person-initiated.
Destructive steps count down, because a phone request is never presence at the PC; only Run now
confirmed on the PC itself skips the countdown, and that flag has no wire representation.


---

## 9. Home pinned sensors

The phone's Home shows the same pinned sensors as the PC Home, and either side can change them. The PC
is the single owner: the list is `DashboardProfile.PinnedSensorIds`, and only the list of sensor names
travels, never cards, positions or themes. Payload records: `remex.core/Models/HomePinnedSensors.cs`;
validation: `remex.core/Validation/HomePinsValidation.cs`.

**Transport and gating.** `RemexMessage` on the authenticated `/ws` channel, `protocolVersion` stays `2`.
The host never sends these to a loopback session and accepts `home_pins_change` only from an
authenticated, non-loopback session. An invalid change is logged and dropped with no reply.

| Record | Field | Type | Meaning |
| :--- | :--- | :--- | :--- |
| `HostCapabilities` | `supportsHomePinsSync` | `bool` | The PC sends `home_pins_sync` and accepts `home_pins_change`. Absent: the phone never sends a change and keeps a phone-local list |

| `type` | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- |
| `home_pins_sync` | host → phone | `homePins` | `HomePinnedSensors { sensorNames, pinnableSensorNames, revision, updatedUtc }` |
| `home_pins_change` | phone → host | `homePinChange` | `HomePinChange { sensorName, pinned }` |

Every home-pins type starts with `home_pins_`. The Android native router forwards that whole prefix to
`RemexCallback.onHomePinsMessage` in one place; a new host → phone type must keep the prefix or it is
dropped without a trace. Both slots are lenient: a wrong-typed field nulls the slot, not the envelope.

- **Names, not ids.** The key is `SensorReading.Name`, compared case-insensitively. A name is non-blank,
  at most 200 characters, with no control characters; a list holds at most 100 names, duplicates removed
  case-insensitively keeping the first.
- **Sync.** Sent once the session has authenticated (straight after `pairing_complete` or
  `reconnect_result`) and after every change; nothing is sent before the PC has published once
  (revision 0), so a phone never mistakes "not loaded yet" for "no pins". `pinnableSensorNames` lists the sensors with a placed
  card on the PC canvas; only those can be pinned durably. `revision` rises per host process; the phone
  ignores an older sync on the same connection and forgets the counter on reconnect.
- **Change.** One sensor per message, never a whole list. The host applies changes in arrival order, so
  changes to different sensors both survive and the later of two changes to one sensor wins. The answer
  is the next `home_pins_sync`; a change the PC cannot honour is answered by resending the unchanged list.


---

## 10. PC logs and diagnostics on the phone

A paired phone can read the PC's captured log and its status rows, read-only. Nothing here writes, clears or
reconfigures anything on the PC. Payload records: `remex.core/Models/DiagnosticsMessages.cs`; validation:
`remex.core/Validation/DiagnosticsValidation.cs`; host: `remex.agent/Services/Diagnostics/PhoneDiagnosticsService.cs`.

**Transport and gating.** `RemexMessage` on the authenticated `/ws` channel, `protocolVersion` stays `2`.
Both requests need a paired session (`RequiresPairing`) and the host additionally answers `refused` to a loopback
session or one that has not proven its identity. At most one request of each kind per second per session
(`rate_limited`). Every string the PC sends is redacted first (secrets, client ids, IP and MAC addresses, file
paths reduced to the file name, e-mail addresses, long key-like strings), and an exception is reduced to its type
and first line. A refusal is still a reply, echoing `correlationId`, so the phone shows a reason rather than waiting.

| `type` | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- |
| `diagnostic_logs_get` | phone → host | `diagnosticLogsRequest` | `DiagnosticLogsRequest { afterSeq, minLevel, max }` |
| `diagnostic_logs_result` | host → phone | `diagnosticLogsResponse` | `DiagnosticLogsResponse { entries[{seq, timeUtc, level, category, message}], lastSeq, truncated, error }` |
| `diagnostic_summary_get` | phone → host | none | none |
| `diagnostic_summary_result` | host → phone | `diagnosticSummaryResponse` | `DiagnosticSummaryResponse { items[{key, state, detail}], error }` |

Every diagnostics type starts with `diagnostic_`; the Android native router forwards that prefix to
`RemexCallback.onDiagnosticMessage` in one place. All slots are lenient: a wrong-typed field nulls the slot, not the
envelope, and the host answers `invalid_request`.

- **Logs request.** `minLevel` is `trace`, `debug`, `information`, `warning`, `error` or `critical` (lower case);
  `max` is 1 to 500; `afterSeq` is 0 or more. `afterSeq` 0 returns the newest page; any other value returns the
  entries after it, oldest first, so a polling phone never skips or repeats a line. An `afterSeq` beyond the PC's
  newest entry (the PC restarted) is served as 0.
- **Logs response.** `entries` are oldest first. `lastSeq` is the value to send as `afterSeq` next: the last entry
  sent when `truncated` is true on an incremental read, otherwise the newest sequence number the PC has, even if
  the filter hid it. `truncated` is true when more matching entries exist than were returned (page cap, or the
  response size cap of about 256 KB, which drops the oldest lines of a newest page).
- **Summary rows.** `key` is one of `listener`, `certificate`, `firewall`, `elevation` (Windows only),
  `autostart`, `capture`, `encoder`, `version`, `uptime`; `state` is `ok`, `warn` or `error`; `detail` is a short
  redacted value. The phone translates the key and keeps an unknown key as plain text.
- **Errors.** `error` is null on success, otherwise `refused`, `rate_limited`, `invalid_request` or `unavailable`.
---

## 11. Phone telemetry alerts

The phone shows and edits the same sensor alert rules as the PC, and the PC's alerts reach the phone's
notification shade while the phone is connected. The PC is the single owner: the rules are
`DashboardProfile.SensorAlerts` (`SensorAlertStore`), and they are evaluated only by the PC's
`SensorAlertTracker`, so the phone never compares a reading with a threshold. Payload records:
`remex.core/Models/SensorAlertWire.cs`; validation: `remex.core/Validation/SensorAlertValidation.cs`.

**Transport and gating.** `RemexMessage` on the authenticated `/ws` channel, `protocolVersion` stays `2`.
The host sends these only to paired phones that hold an open session which proved its identity, never to
a loopback session, and accepts the three requests only from an authenticated, non-loopback session. A
phone that is not connected is simply not told: there is no queue, and the phone asks for the rules again
each time it connects.

| Record | Field | Type | Meaning |
| :--- | :--- | :--- | :--- |
| `HostCapabilities` | `supportsSensorAlerts` | `bool` | The PC sends the alert messages below and accepts the three requests. Absent: the phone hides its alert controls |

| `type` | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- |
| `sensor_alert_fired` | host → phone | `sensorAlertFired` | `SensorAlertFiredEvent { sensorName, displayName, value, unit, threshold, direction, severity, firedAtUtc }` |
| `sensor_alerts_get` | phone → host | none | none. The answer is `sensor_alert_rules` |
| `sensor_alert_set` | phone → host | `sensorAlertChange` | `SensorAlertChange { sensorName, threshold, direction, severity }`. Adds the rule, or replaces the sensor's existing one |
| `sensor_alert_remove` | phone → host | `sensorAlertRemoval` | `SensorAlertRemoval { sensorName }` |

`sensor_alert_rules` (host → phone, envelope property `sensorAlertRules`, payload
`SensorAlertRules { rules, revision, updatedUtc }`, each rule `SensorAlertRule { sensorName, displayName,
unit, currentValue, threshold, direction, severity }`) is how the PC answers `sensor_alerts_get`,
`sensor_alert_set` and `sensor_alert_remove`, but it is a broadcast, not a reply to the asker: the host
sends it to every paired, identity-proven phone that is connected (never loopback), each send under a
5 second limit and all of them at once, so one stalled phone does not delay the rest. It is also sent
whenever the PC's rules change by any other route, and once when the PC's UI first starts answering
(a `sensor_alerts_get` that arrived before then is not lost). It carries the whole list every time, and
close-together requests may be answered by one publish. If the PC's UI is not running its alert bridge,
a request is dropped and nothing is sent, so a phone should treat a missing answer as "no change".
A session may make at most 10 alert requests in any 10 seconds; past that a request is not applied, and
the phone is sent the unchanged rules instead, so its optimistic edit is put back.

Every alert type starts with `sensor_alert_`. The Android native router forwards that whole prefix to
`RemexCallback.onSensorAlertMessage` in one place; a new host → phone type must keep the prefix or it is
dropped without a trace. All four slots are lenient: a wrong-typed field nulls the slot, not the envelope.

- **Direction and severity are names.** `"Above"` / `"Below"` and `"Warning"` / `"Critical"`, verbatim.
  Any other name, or a number that is not one of them, makes the request malformed.
- **Firing.** `sensor_alert_fired` is sent exactly when the PC raises its own alert for the rule, so the
  tracker's 60 second per-sensor cooldown applies to phones as well; there is no second evaluator.
  `value` is the reading that crossed `threshold`, in `unit`.
- **Rules.** `currentValue` is the sensor's latest reading when the PC has one (absent otherwise). `revision`
  rises per host process; the phone ignores an older list on the same connection and forgets the counter on
  reconnect. A list holds at most 100 rules.
- **Requests.** The PC applies a request on its UI thread through `SensorAlertStore` (so its own Alerts
  list refreshes and the profile is saved) and answers by sending `sensor_alert_rules`, accepted or not. A
  refused request is answered with the unchanged list, which puts the phone's optimistic edit back. A set
  is refused when: the sensor name is blank, over 200 characters or has control characters; the threshold
  is not a finite number within ±1e12; the direction or severity is unknown; the PC does not know a sensor
  by that name (unless it already has a rule for it, which can always be edited or removed); or adding the
  rule would make more than 100.

---

## 12. Live peek

A paired phone can ask for one small still of the PC screen, to show on its Home PC card and Desktop tab
(RemEx-xxz5f). Payload records: `remex.core/Models/DesktopPeekRequest.cs`, `DesktopPeekResponse.cs`; validation:
`remex.core/Validation/DesktopPeekValidation.cs`; host: `remex.agent/Services/Screenshot/DesktopPeekService.cs`.

**Transport and gating.** `RemexMessage` on the authenticated `/ws` channel, `protocolVersion` stays `2`. The
request needs a paired session (`RequiresPairing`), and the host ignores it from a loopback session or one that
has not proven its identity. Pull-only: the host never sends a peek nobody asked for, so a phone that does not
know the type never receives it.

| Record | Field | Type | Meaning |
| :--- | :--- | :--- | :--- |
| `HostCapabilities` | `supportsDesktopPeek` | `bool` | The PC answers `desktop_peek_request`. Windows only for now. Absent: the phone keeps its placeholder and never asks |

| `type` | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- |
| `desktop_peek_request` | phone → host | `desktopPeekRequest` | `DesktopPeekRequest { maxWidth }` |
| `desktop_peek_response` | host → phone | `desktopPeekResponse` | `DesktopPeekResponse { state, jpegBase64, width, height }` |

The response echoes the request's `correlationId`. `desktop_peek_response` has no family prefix, so the Android
native router has its own line for it and forwards the payload (not the envelope) to `RemexCallback.onDesktopPeek`.

- **Request.** `maxWidth` is 160 to 480. A request out of range, or a second one from the same phone within
  1 second of the last, gets no reply at all; the phone's own timeout covers it.
- **States.** `ok` carries an opaque JPEG (base64) at most `maxWidth` wide, aspect kept, at most 256 KB before
  base64. Every other state carries no image and means nothing was captured: `held` (the person at the PC pressed
  Stop for this phone in the last 60 seconds, or its stream is on hold), `locked` (the PC is locked), `busy` (any
  remote-desktop stream is live), `unavailable` (the display is off, the frame was stale, or the capture failed).
  The host checks them in that order.
- **What it is not.** A peek is answered from the screenshot path. It never joins the `/ws/desktop` viewers, never
  takes a stream over, never moves the capture target (it shows whatever display the capture is on) and never
  keeps the PC awake. The PC shows a quiet dot on its tray icon from an `ok` reply until 5 seconds after the last.

## 13. Phone screen

The PC can show a paired phone's screen in a window, once the phone's owner agrees on the phone (RemEx-lycq5).
Phase 2 adds control from the PC, which the phone's owner turns on separately (see **Control** below). Payload
records: `remex.core/Messages/PhoneScreen/PhoneScreenMessages.cs`; validation:
`remex.core/Validation/PhoneScreenValidation.cs` and `PhoneScreenInputValidation.cs`; frame header:
`remex.core/Models/PhoneFrameEnvelope.cs`; host:
`remex.agent/Services/PhoneScreen/PhoneScreenRelay.cs` (on `/ws`) and `PhoneScreenSessionService.cs` (the session
and the uplink).

**Capability.** `ClientCapabilities.supportsPhoneScreen` (`bool`), sent by the phone in its capabilities. The PC
lists a phone, and asks it, only when that phone's proven session reported `true`. The Android build sets it in
`RemexNativeClient.BuildCapabilities`.

**Two sockets.** The control messages travel the phone's authenticated `/ws` channel as `RemexMessage`,
`protocolVersion` stays `2`. The picture travels a second socket the phone opens, `WSS /ws/phone-screen`, which
also carries `phone_screen_meta`, `phone_screen_keyframe`, `phone_screen_tune` and `phone_screen_input`. The phone opens every socket;
the PC never dials out.

| `type` | Socket | Direction | Envelope property | Payload record |
| :--- | :--- | :--- | :--- | :--- |
| `phone_screen_request` | `/ws` | PC → phone | `phoneScreenRequest` | `{ requestId, inReplyTo?, streamToken, pcName, wantsControl, maxFps, maxLongEdge, bitrateKbps }` |
| `phone_screen_stop` | `/ws` | PC → phone | `phoneScreenStop` | `{ sessionId }` |
| `phone_screen_offer` | `/ws` | phone → PC | `phoneScreenOffer` | `{ offerId }` |
| `phone_screen_response` | `/ws` | phone → PC | `phoneScreenResponse` | `{ requestId, accepted, reason?, capabilities? }` |
| `phone_screen_state` | `/ws` | phone → PC | `phoneScreenState` | `{ sessionId, state, reason? }` |
| `phone_screen_meta` | uplink | phone → PC | `phoneScreenMeta` | `{ sessionId, streamSerial, width, height, rotation, fps, bitrateKbps, encoderName?, capturedScope, capabilities? }` |
| `phone_screen_keyframe` | uplink | PC → phone | `phoneScreenKeyframe` | `{ sessionId }` |
| `phone_screen_tune` | uplink | PC → phone | `phoneScreenTune` | `{ sessionId, fps, bitrateKbps }` |
| `phone_screen_input` | uplink | PC → phone | `phoneScreenInput` | `{ sessionId, seq, streamSerial, kind, x?, y?, x2?, y2?, durationMs?, dy?, scale?, keyName?, meta?, text? }` |

- **Ids.** `sessionId` is always the `requestId` the PC minted. Ids are at most 64 characters. `inReplyTo` is set
  when the request answers a phone's `phone_screen_offer`, and carries its `offerId`.
- **Request.** `streamToken` is 43 characters of base64url, single use, bound to that phone and that request, and
  expires after 90 seconds. `wantsControl` asks for control; the PC window always sets it, and a phone whose
  owner chose "share one app" then shows the whole-screen dialog instead when control is on (control needs the whole
  screen). Limits: `maxFps` 1 to 120, `bitrateKbps` 1 to 100000, `maxLongEdge` 1 to 8192.
- **Response.** `accepted: false` ends the session with `reason`: `declined`, `busy`, `unsupported`, `locked`,
  `battery`, `thermal` or `expired`. `capabilities` is `{ control, typing, apps, copy }`, what the phone allows at
  the moment it accepts. The PC reads `control` and `typing`; `apps` and `copy` are always `false` and unused. A
  phone that sends no `capabilities` (a phase 1 phone) gets no control.
- **State.** `state` is `started` or `stopped`. `stopped` ends the session with `reason`: `user`, `pc`, `system`,
  `locked`, `thermal`, `battery`, `disconnected`, `uplink`, `expired` or `error`.
- **Reasons the PC does not recognise** are read as `unknown`. Free text is never shown as a reason.
- **Replies count only** from a proven, non-loopback session of the phone that was asked, and only for the
  request in progress.
- **One session per PC.** A new request stops the one in progress first. An offer that arrives while one is in
  progress is dropped.

**`/ws/phone-screen` admission**, in this order. The first failure ends it.

1. The connection is not loopback (IPv4-mapped loopback included), and the remote address is known. There is no
   loopback bypass of any kind. Refused with HTTP 403 and logged.
2. The `clientId` query parameter names a paired phone. Refused with HTTP 401.
3. The socket is accepted and the phone proves possession of its pairing secret: the same `reconnect_challenge`
   / `reconnect_proof` exchange as `/ws/files`. Refused by closing with `1008` (policy violation).
4. The `token` query parameter is that phone's pending `streamToken`. It is spent only here, after the proof, so a
   failed proof leaves it usable. Refused by closing with `1008`.

An admitted uplink that is not for the session in progress, or arrives after one is attached, is closed with
`1008`.

**Uplink messages.** Text messages are at most 16 KiB; binary messages at most 28 bytes plus 4 MiB. Anything larger
closes the uplink with `1008` and ends the session with `protocol`. Text other than `phone_screen_meta` is ignored.

- **Meta.** Must name the session, pass validation (`rotation` 0, 90, 180 or 270; `capturedScope` `screen` or
  `app`; `streamSerial` not negative) and have a long edge no larger than `maxLongEdge` rounded up to a multiple of
  16. Otherwise the session ends with `protocol`. The first meta makes the session live. A meta with a larger
  `streamSerial` starts a new stream at its size; a smaller one is ignored. Optional `capabilities` is
  `{ control, typing }`: absent means unchanged, and the latest report (response or meta) wins in either direction.
  The phone re-sends meta whenever either value changes, including when Android unbinds its control service. Its
  `apps` and `copy` fields, if present, are ignored.
- **Keyframe requests** from the PC are sent at most once a second. **Tune** changes the phone's frame rate and
  bitrate within the request's limits.

**Frames.** Each binary message is one H.264 access unit (Annex B) behind a 28-byte header, little-endian:

| Bytes | Field | Value |
| :--- | :--- | :--- |
| 0 to 3 | magic | `RPXF` (ASCII) |
| 4 | version | `1` |
| 5 | codec | `1` = H.264 |
| 6 | flags | bit 0 = keyframe; other bits `0` |
| 7 | reserved | `0` |
| 8 to 15 | `streamSerial` | `int64`, the meta it belongs to |
| 16 to 23 | `sequence` | `int64` |
| 24 to 27 | `payloadLength` | `int32`, 0 to 4 MiB, equal to the bytes that follow |

A message that does not parse as this header (a `/ws/desktop` `RDXF` frame included) ends the session with
`protocol`. Frames that arrive before the first meta, or whose `streamSerial` is not the current one, are dropped.

**Control (phase 2).** `phone_screen_input` carries one tap, gesture, key or piece of text from the PC window to the
phone, as a text message down the uplink the phone already opened; there is no new socket and no new message type,
and `protocolVersion` stays `2`. Both sides validate every field: the PC before it queues the input
(`PhoneScreenInputValidation.TryNormalize`), the phone again before it acts (`PhoneScreenWire.kt`, `ControlGate.kt`).
A field the kind does not use refuses the input, and an explicit `null` counts as omitted.

| Field | Meaning |
| :--- | :--- |
| `sessionId` | The session's `requestId`. |
| `seq` | `int64` from 1, +1 per message the PC sends, per session. The phone drops `seq` at or below the last one it saw. |
| `streamSerial` | The serial of the latest meta the PC had when the input was made. The phone drops a mismatch, so an input aimed at the picture before a rotation never lands. |
| `x`, `y`, `x2`, `y2` | `float`, 0 to 1 of the meta's width and height, origin top-left. Not finite refuses on both sides. Finite but out of range is clamped to the edge by the PC and refused by the phone. |
| `durationMs` | `int`, milliseconds. |
| `dy` | `float`, wheel detents, positive = wheel up. |
| `scale` | `float`, end span divided by start span. |
| `keyName` | A global action or a named key, by kind. |
| `meta` | Bitmask, 1 Shift, 2 Ctrl, 4 Alt (0 to 7). Sent for `key` only; the PC leaves it out of every other kind. |
| `text` | Committed characters. |
| `phase` | `touch` only: `down`, `move`, `up` or `cancel`. Any other value, or `phase` on any other kind, refuses the input on both sides. |

| `kind` | Fields | Bounds and what the phone does |
| :--- | :--- | :--- |
| `touch` | `phase, x, y` | One step of a held finger the phone follows live (RemEx-lycq5.18). `down` puts a finger down at `x, y`, lifting any finger already down first. `move` moves the held finger (only the latest target matters), `up` moves it there and lifts it, `cancel` lifts it where it is and ignores `x, y`. `move`, `up` and `cancel` with no finger down do nothing. The phone lifts a finger that hears no `touch` for 1500 ms, and when control is switched off, the share stops or becomes one app, the `streamSerial` changes, or its control service is interrupted. Gated like `tap`; `typing` is not needed. |
| `tap` | `x, y` | One 50 ms stroke. |
| `longPress` | `x, y`, optional `durationMs` | 300 to 3000 ms; omitted means 600. |
| `swipe` | `x, y, x2, y2, durationMs` | 30 to 3000 ms, required. |
| `scroll` | `x, y, dy` | -10 to 10, not 0. The phone swipes 0.12 of the screen height per detent, at most 0.8, finger moving down for positive `dy`. |
| `pinch` | `x, y, scale`, optional `durationMs` | `scale` 0.25 to 4 and at least 0.01 away from 1; `x, y` is the centre; 50 to 1000 ms, omitted means 200. Two symmetric strokes. |
| `global` | `keyName` | `back`, `home`, `recents`, `notifications`, `lock`, `allApps` (the phone's app search; added by RemEx-lycq5.17). A phone older than a name refuses it as invalid, like any unknown name, and the session carries on. |
| `key` | `keyName, meta` | `Enter`, `Backspace`, `Delete`, `ArrowLeft`, `ArrowRight`, `ArrowUp`, `ArrowDown`, `Tab`, `Escape`. Enter uses the field's editor action when it declares one. |
| `text` | `text` | 1 to 4096 UTF-16 units; CRLF becomes LF; a lone surrogate or a control character other than LF and Tab refuses it. |

**The PC's gate** (`PhoneScreenSessionService.SendInput`, the only place a `phone_screen_input` is built). It never
throws and never blocks; it answers `Queued` or why not (`NotLive`, `ControlOff`, `AppScoped`, `TypingOff`,
`Invalid`, `Busy`, `Throttled`). An input is admitted only while the session is live, asked for control, shares the
whole screen (`capturedScope` `screen`), and the phone's latest report says `control`; `key` and `text` also need
`typing`. Admitted inputs go into a per-session queue of at most 32 (a full queue refuses the new one) and one pump
sends them in order through the same per-socket send gate as keyframe and tune. The pump checks each input again
as it leaves the queue: if control or typing has gone off, the share became one app, or a new `streamSerial`
arrived, the input is discarded. Anything queued longer than 750 ms is discarded, never sent late. Scrolls at the
same point merge into the last queued scroll (same direction, at most 10 detents) and go at most once per 50 ms;
everything else shares a budget of 60 a second with bursts of 20. Ending the session empties the queue and stops
the pump, even when sending `phone_screen_stop` fails.

Touch inputs have their own queue rules, so a finger the PC put down is always lifted. A `touch` `move` replaces a
`move` of the same `streamSerial` at the tail of the queue (with a fresh age), and a `move` the budget refuses is
just dropped, since the next one carries the position. `up` and `cancel` are never refused for the budget or a full
queue while the gate allows them: they take no budget, and the 750 ms age rule never discards them. A full queue
makes room for one by dropping a queued touch input, its oldest `move`, else its oldest `down`. It never drops a
tap, key or text it already answered `Queued`: with no touch input to drop, the lift goes in one over the cap of 32.
That can happen only once at a time. An `up` or `cancel` straight after another one is answered `Queued` without
being queued again, because the phone would ignore it, and every other input finds the queue full, so nothing joins
behind the lift until the queue drains below the cap. The queue therefore never holds more than 33. A queued lift is
still discarded as it leaves the queue if control went off, the share became one app or the `streamSerial` changed;
the phone lifts the finger itself in each of those cases. `down` uses the normal budget.

**The PC window's left button** (`PhonePointerMapper`, `PhoneWindow`). Pressing on the picture sends `down` at once
(after the click that only activates the window, which sends nothing); if the `down` is refused the press is
forgotten and nothing more is sent for it. While the button is held the pointer is captured, a pointer off the
picture is clamped to its edge, moves go as `move` at most every 33 ms (one that is refused is tried again 33 ms
later, even if the pointer has not moved since), and a pointer held still repeats its `move`
every 400 ms so the phone's 1500 ms watchdog keeps the finger down. Releasing sends `up` (or `cancel`, if the picture
changed shape under it). Losing the pointer capture, the window losing focus or closing, control being paused or
switched off, the picture going away and the session ending send `cancel`; a `cancel` is the one input the window
sends while control is paused or the picture and meta disagree, and the service's gate still decides. The left
button no longer sends `tap`, `longPress` or `swipe`; the other buttons, the wheel, Ctrl+wheel, the navigation
buttons and keys are unchanged.

**Frame size.** The phone drops any uplink text message over 16,384 bytes of UTF-8 without reading it. The PC cuts
typed and pasted text so that each piece is at most 4096 units **and** at most 15 KiB once escaped as JSON
(`PhoneScreenInputValidation.SplitText`, `MaxTextJsonBytes`), and refuses a single `text` over that; the remaining
KiB is room for the envelope. Characters outside the Basic Multilingual Plane, such as emoji, are always escaped
(12 bytes each), so 4096 units of emoji would otherwise come to about 24 KiB.

**The phone's gate** (`ControlGate.kt`, one input at a time on one consumer, never the socket's reader thread). The
phone is the trust boundary and refuses an input, sending nothing back, when:
- the APK was built with `-Premex.control=false` (the Gradle property removes the accessibility service from the
  merged manifest, and the phone reports `control: false`);
- `screen_pc_may_control` is off. It is read fresh from DataStore for every input, never from a cached value;
- the session, `seq` or `streamSerial` does not match, or the share is one app;
- the control service is not connected, or the phone is locked;
- the phone did not report `control` (or, for `key` and `text`, `typing`) for this session.

`key` and `text` wait up to 1.5 s for a focused field with an input connection, then are dropped. After one such
timeout the next keys and text are refused at once, until a field is focused or a tap or global action is
performed. Gestures do not wait: each `dispatchGesture` returns before the next input starts, so a burst never
cancels the gesture in flight, and neighbouring queued scrolls at the same point are merged. The phone reports
`control: true` only when the build switch, `screen_pc_may_control` and the connected service all allow it and the
capture is the whole screen; `typing` follows `control`. While a live session reports `control: true` the phone's
notification says the PC is controlling it.

**Live touch on the phone** (`touch` with `phase` `down`, `move`, `up` or `cancel`; RemEx-lycq5.18). `phase` is
required on a `touch` and refused on every other kind; any other value, a missing `x` or `y`, or any other field
refuses the input. Every touch message goes through the gate above like a `tap`, `screen_pc_may_control` read fresh
each time, and never waits for typing. The phone holds one finger (`LiveTouch.kt`, replayed by
`RemexControlService` as one continued stroke): `down` presses at `x, y` (lifting a finger already down first),
`move` moves it, `up` moves there and lifts, `cancel` lifts where it is and ignores its point. `move`, `up` and
`cancel` with no finger down are ignored. The finger advances in 30 ms segments, each starting where the last
ended and sent only once the last has finished, so a burst of moves goes straight to the latest point; when the
pointer has not reached another whole pixel, nothing is sent and the finger stays down (Android rounds gesture
points to pixels and cancels a continuation that neither moves nor lifts, without lifting the finger, RemEx-mvikw). The finger is lifted where it is when no
touch message arrives for 1.5 s, when a touch message is refused because control is off, the phone locked, the
service is gone, the share is one app, control was not reported or the `streamSerial` is stale, and when the
switch turns off, the share stops or a new `streamSerial` starts. If Android cancels or refuses a segment (the owner
touched the screen, or Android would not continue the stroke), the finger is lifted where it is and moves and ups are
ignored until the next `down`. Any other gesture drops a
held finger before it runs.

**How a session ends on the PC.** The PC reports one machine code: the phone's reason as above, or its own:
`timeout` (no live picture before the token expired), `disconnected` (the phone's `/ws` session or its uplink
closed), `not_connected` (the phone was not reachable when asked), `unsupported` (the phone did not report
`supportsPhoneScreen`), `decoder_missing` (no ffmpeg on this PC; the phone is not asked), `decoder_failed`,
`protocol`, `replaced` (a new request took over), or the reason the PC's window gave when it stopped (`closed`,
`idle`). When the PC ends a session it sends `phone_screen_stop` unless the phone ended it, revokes the token and
closes the uplink.
