using System.Text.Json.Serialization;
using Remex.Core.Models;
using Remex.Core.Models.IPC;

namespace Remex.Core.Messages;

/// <summary>
/// Lightweight JSON envelope for all Remex IPC messages.
/// </summary>
/// <remarks>
/// <para>
/// ONE ENVELOPE, MANY PAYLOADS. <see cref="Type"/> is the discriminator and everything else is
/// optional; a message carries exactly one payload and leaves the other slots null. The slots follow
/// a strict convention that is worth stating once instead of on each of the thirty-odd properties:
/// <b>the property name is the payload type name</b> (<c>FileTransferStart? FileTransferStart</c>),
/// and the matching <see cref="MessageTypes"/> constant is the same name in snake_case
/// (<c>file_transfer_start</c>). For the types that CARRY a payload the mapping runs both ways, so
/// no lookup table is needed. The reverse is not total: plenty of constants name payload-free
/// messages (<c>ping</c>, <c>desktop_start</c>, <c>desktop_frame</c>) and a few carry a payload under
/// a different name (<c>desktop_input</c> arrives in the <c>InputEvent</c> slot). The individual
/// slots are left undocumented on purpose — a summary on each could only restate its own name.
/// </para>
/// <para>
/// WHAT IS NOT SELF-EVIDENT, and what actually bites:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>Adding a slot is backward compatible; renaming one is not.</b> A new optional property is
/// invisible to older peers, so it needs no <see cref="ProtocolVersion"/> bump. Changing a name or a
/// meaning does, on BOTH sides in the same release — a version mismatch produces silent
/// deserialization failures, not clean errors.
/// </description></item>
/// <item><description>
/// <b>An unrecognised type is dropped in silence.</b> Neither end errors on a type it does not know,
/// so a new host → client message reaches the Android app only if it is also routed to a JNI
/// callback. <c>file_*</c> types are covered by prefix; anything else needs explicit wiring, and
/// forgetting it once bricked all of v3 file transfer with a misleading "peer did not respond"
/// (RemEx-y6x6). Always test a new client-bound type round-trip on a real device.
/// </description></item>
/// <item><description>
/// <b>The envelope is source-generated, not reflected.</b> <c>Remex.Core</c> compiles to a NativeAOT
/// library, so every payload type must be registered in the serializer context; a type that is not
/// silently fails to serialize in the Android build only.
/// </description></item>
/// </list>
/// </remarks>
public sealed record RemexMessage
{
    /// <summary>
    /// Message type discriminator (e.g. "ping", "pong").
    /// </summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>
    /// Protocol version for forward/backward compatibility.
    /// Defaults to 2 in RemEx 2.0; host rejects messages with ProtocolVersion &lt; 2.
    /// </summary>
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; init; } = 2;

    /// <summary>
    /// Unique identifier for the client, used to track paired sessions across reconnections.
    /// </summary>
    [JsonPropertyName("clientId")]
    public string? ClientId { get; init; }

    /// <summary>
    /// UTC ticks at the time the message was created, used for latency measurement.
    /// </summary>
    [JsonPropertyName("timestamp")]
    public long? Timestamp { get; init; }

    /// <summary>
    /// Optional payload attached for telemetry streaming.
    /// </summary>
    [JsonPropertyName("telemetry")]
    public TelemetryPayload? Telemetry { get; init; }

    /// <summary>Command action name (e.g. "Shutdown", "Lock").</summary>
    [JsonPropertyName("commandAction")]
    public string? CommandAction { get; init; }

    /// <summary>Command parameters (e.g. for WoL MAC address).</summary>
    [JsonPropertyName("commandParameters")]
    public Dictionary<string, string>? CommandParameters { get; init; }

    /// <summary>Whether the command succeeded (for response messages).</summary>
    [JsonPropertyName("commandSuccess")]
    public bool? CommandSuccess { get; init; }

    /// <summary>Response message from command execution.</summary>
    [JsonPropertyName("commandMessage")]
    public string? CommandMessage { get; init; }

    /// <summary>Launcher sync list.</summary>
    [JsonPropertyName("launcherEntries")]
    public List<Remex.Core.Models.AppEntry>? LauncherEntries { get; init; }

    /// <summary>Single launcher entry for add/remove.</summary>
    [JsonPropertyName("launcherEntry")]
    public Remex.Core.Models.AppEntry? LauncherEntry { get; init; }

    /// <summary>List of running processes.</summary>
    [JsonPropertyName("processList")]
    public List<Remex.Core.Models.ProcessInfo>? ProcessList { get; init; }

    /// <summary>
    /// On a <c>process_list_request</c>: true asks for each process as
    /// <see cref="Remex.Core.Models.ProcessInfo.ToSlim"/> (perf audit P4-10). Optional and additive —
    /// a host that predates it ignores it and sends the full list, and a request without it gets the
    /// full list — so it needs no <c>protocolVersion</c> bump.
    /// </summary>
    [JsonPropertyName("processListSlim")]
    public bool? ProcessListSlim { get; init; }

    /// <summary>Capability summary for the active host runtime.</summary>
    [JsonPropertyName("hostCapabilities")]
    public Remex.Core.Models.HostCapabilities? HostCapabilities { get; init; }

    /// <summary>What the CLIENT can do. Absent from every build before RemEx-220r, and absence means
    /// "none of it" — see <see cref="Remex.Core.Models.ClientCapabilities"/>.</summary>
    [JsonPropertyName("clientCapabilities")]
    public Remex.Core.Models.ClientCapabilities? ClientCapabilities { get; init; }

    /// <summary>Remote desktop input event.</summary>
    [JsonPropertyName("inputEvent")]
    public Remex.Core.Models.InputEvent? InputEvent { get; init; }

    /// <summary>Remote desktop streaming configuration.</summary>
    [JsonPropertyName("desktopConfig")]
    public Remex.Core.Models.DesktopConfig? DesktopConfig { get; init; }

    /// <summary>Remote desktop screen metadata.</summary>
    [JsonPropertyName("desktopMeta")]
    public Remex.Core.Models.DesktopMeta? DesktopMeta { get; init; }

    /// <summary>Remote desktop display enumeration response.</summary>
    [JsonPropertyName("desktopDisplayCatalog")]
    public Remex.Core.Models.DesktopDisplayCatalog? DesktopDisplayCatalog { get; init; }

    /// <summary>Remote desktop in-session target switch request.</summary>
    [JsonPropertyName("desktopTargetSwitch")]
    public Remex.Core.Models.DesktopTargetSwitchRequest? DesktopTargetSwitch { get; init; }

    /// <summary>Remote desktop window query request.</summary>
    [JsonPropertyName("desktopWindowQuery")]
    public Remex.Core.Models.DesktopWindowQuery? DesktopWindowQuery { get; init; }

    /// <summary>Remote desktop window action request.</summary>
    [JsonPropertyName("desktopWindowAction")]
    public Remex.Core.Models.DesktopWindowAction? DesktopWindowAction { get; init; }

    /// <summary>High-rate pointer/stylus sample batch (Stage 3 — Android → host).</summary>
    [JsonPropertyName("desktopPointerBatch")]
    public Remex.Core.Models.DesktopPointerBatch? DesktopPointerBatch { get; init; }

    /// <summary>Stream surface descriptor (Stage 3 — host → client).</summary>
    [JsonPropertyName("desktopStreamDescriptor")]
    public Remex.Core.Models.DesktopStreamDescriptor? DesktopStreamDescriptor { get; init; }

    /// <summary>Explicit remote cursor state for first-party clients.</summary>
    [JsonPropertyName("desktopCursorState")]
    public Remex.Core.Models.DesktopCursorState? DesktopCursorState { get; init; }

    /// <summary>Explicit remote cursor shape payload for first-party clients.</summary>
    [JsonPropertyName("desktopCursorShape")]
    public Remex.Core.Models.DesktopCursorShape? DesktopCursorShape { get; init; }

    /// <summary>Remote desktop window query/action response.</summary>
    [JsonPropertyName("desktopWindowResult")]
    public Remex.Core.Models.DesktopWindowResult? DesktopWindowResult { get; init; }

    /// <summary>Human-readable error/diagnostic text sent by the host.</summary>
    [JsonPropertyName("errorText")]
    public string? ErrorText { get; init; }

    /// <summary>
    /// Correlation identifier used to match a command response to its originating request.
    /// The client embeds a generated ID when sending a command; the host echoes it back in
    /// the response so the client can complete the correct awaiter.
    /// Null for messages that do not participate in request-response pairing.
    /// </summary>
    [JsonPropertyName("correlationId")]
    public string? CorrelationId { get; init; }

    // ── 2.0 Pairing ──

    [JsonPropertyName("pairingRequest")]
    public PairingRequest? PairingRequest { get; init; }

    [JsonPropertyName("pairingResponse")]
    public PairingResponse? PairingResponse { get; init; }

    [JsonPropertyName("pairingComplete")]
    public PairingComplete? PairingComplete { get; init; }

    /// <summary>v2 host proof, set only on a successful <c>pairing_complete</c> reply.</summary>
    [JsonPropertyName("pairingResult")]
    public PairingResult? PairingResult { get; init; }

    /// <summary>Block code and remaining seconds, set only on the two block-carrying <c>pairing_error</c> replies.</summary>
    [JsonPropertyName("pairingErrorInfo")]
    public PairingErrorInfo? PairingErrorInfo { get; init; }

    /// <summary>Host → client reconnect challenge (proof-of-possession nonce).</summary>
    [JsonPropertyName("reconnectChallenge")]
    public ReconnectChallenge? ReconnectChallenge { get; init; }

    /// <summary>Client → host reconnect proof (HMAC over the challenge nonce).</summary>
    [JsonPropertyName("reconnectProof")]
    public ReconnectProof? ReconnectProof { get; init; }

    /// <summary>Host → client reconnect acknowledgement (the proof verified; the socket is paired).</summary>
    [JsonPropertyName("reconnectResult")]
    public ReconnectResult? ReconnectResult { get; init; }

    // ── 2.0 File Transfer ──

    [JsonPropertyName("fileTransferStart")]
    public FileTransferStart? FileTransferStart { get; init; }

    [JsonPropertyName("fileTransferChunk")]
    public FileTransferChunk? FileTransferChunk { get; init; }

    [JsonPropertyName("fileTransferEnd")]
    public FileTransferEnd? FileTransferEnd { get; init; }

    [JsonPropertyName("fileTransferCancel")]
    public FileTransferCancel? FileTransferCancel { get; init; }

    [JsonPropertyName("fileTransferProgress")]
    public FileTransferProgress? FileTransferProgress { get; init; }

    [JsonPropertyName("fileRootsRequest")]
    public FileRootsRequest? FileRootsRequest { get; init; }

    [JsonPropertyName("fileRootsResponse")]
    public FileRootsResponse? FileRootsResponse { get; init; }

    [JsonPropertyName("fileBrowseRequest")]
    public FileBrowseRequest? FileBrowseRequest { get; init; }

    [JsonPropertyName("fileBrowseResponse")]
    public FileBrowseResponse? FileBrowseResponse { get; init; }

    [JsonPropertyName("fileManageRequest")]
    public FileManageRequest? FileManageRequest { get; init; }

    [JsonPropertyName("fileManageResponse")]
    public FileManageResponse? FileManageResponse { get; init; }

    [JsonPropertyName("fileHashRequest")]
    public FileHashRequest? FileHashRequest { get; init; }

    [JsonPropertyName("fileHashResponse")]
    public FileHashResponse? FileHashResponse { get; init; }

    [JsonPropertyName("fileRootManageRequest")]
    public FileRootManageRequest? FileRootManageRequest { get; init; }

    [JsonPropertyName("fileRootManageResponse")]
    public FileRootManageResponse? FileRootManageResponse { get; init; }

    // ── 2.1 File Sharing Overhaul (protocolVersion 3) ──
    // All additive and nullable; v2 peers ignore them and keep the legacy base64 path.

    [JsonPropertyName("fileTransferOffer")]
    public FileTransferOffer? FileTransferOffer { get; init; }

    [JsonPropertyName("fileTransferReady")]
    public FileTransferReady? FileTransferReady { get; init; }

    [JsonPropertyName("fileTransferComplete")]
    public FileTransferComplete? FileTransferComplete { get; init; }

    [JsonPropertyName("fileTransferResult")]
    public FileTransferResult? FileTransferResult { get; init; }

    [JsonPropertyName("fileTransferControl")]
    public FileTransferControl? FileTransferControl { get; init; }

    [JsonPropertyName("fileVolumesRequest")]
    public FileVolumesRequest? FileVolumesRequest { get; init; }

    [JsonPropertyName("fileVolumesResponse")]
    public FileVolumesResponse? FileVolumesResponse { get; init; }

    [JsonPropertyName("fileSearchRequest")]
    public FileSearchRequest? FileSearchRequest { get; init; }

    [JsonPropertyName("fileSearchResponse")]
    public FileSearchResponse? FileSearchResponse { get; init; }

    [JsonPropertyName("fileManifestRequest")]
    public FileManifestRequest? FileManifestRequest { get; init; }

    [JsonPropertyName("fileManifestResponse")]
    public FileManifestResponse? FileManifestResponse { get; init; }

    [JsonPropertyName("fileMetadataRequest")]
    public FileMetadataRequest? FileMetadataRequest { get; init; }

    [JsonPropertyName("fileMetadataResponse")]
    public FileMetadataResponse? FileMetadataResponse { get; init; }

    [JsonPropertyName("fileThumbnailRequest")]
    public FileThumbnailRequest? FileThumbnailRequest { get; init; }

    [JsonPropertyName("fileThumbnailResponse")]
    public FileThumbnailResponse? FileThumbnailResponse { get; init; }

    [JsonPropertyName("fileReadRangeRequest")]
    public FileReadRangeRequest? FileReadRangeRequest { get; init; }

    [JsonPropertyName("fileReadRangeResponse")]
    public FileReadRangeResponse? FileReadRangeResponse { get; init; }

    [JsonPropertyName("fileConsentRequest")]
    public FileConsentRequest? FileConsentRequest { get; init; }

    [JsonPropertyName("fileConsentResponse")]
    public FileConsentResponse? FileConsentResponse { get; init; }

    [JsonPropertyName("filePushOffer")]
    public FilePushOffer? FilePushOffer { get; init; }

    [JsonPropertyName("filePushResponse")]
    public FilePushResponse? FilePushResponse { get; init; }

    /// <summary>
    /// PIN payload for <see cref="MessageTypes.PairingPinResponse"/>. Null when the transport is
    /// untrusted OR no pairing session is active (deliberately indistinguishable — mirrors the
    /// <c>GET /pairing-pin</c> 404-for-both design). Optional addition; no protocolVersion bump.
    /// </summary>
    [JsonPropertyName("pairingPin")]
    public PairingPinInfo? PairingPin { get; init; }

    /// <summary>
    /// Text destined for the PC clipboard, for <see cref="MessageTypes.ClipboardPush"/>. Optional
    /// addition; no protocolVersion bump.
    /// </summary>
    [JsonPropertyName("clipboardPush")]
    public Remex.Core.Models.ClipboardPush? ClipboardPush { get; init; }

    /// <summary>
    /// The PC's clipboard, for <see cref="MessageTypes.ClipboardContent"/>. Optional addition; no
    /// protocolVersion bump.
    /// </summary>
    [JsonPropertyName("clipboardContent")]
    public Remex.Core.Models.ClipboardContent? ClipboardContent { get; init; }

    /// <summary>What the PC did with a pushed clipboard, for <see cref="MessageTypes.ClipboardPushResult"/>.</summary>
    [JsonPropertyName("clipboardPushResult")]
    public Remex.Core.Models.ClipboardPushResult? ClipboardPushResult { get; init; }

    /// <summary>
    /// What the PC is playing, for <see cref="MessageTypes.MediaState"/> (RemEx-xx6xf). Optional
    /// addition; no protocolVersion bump.
    /// </summary>
    /// <remarks>
    /// HOST TO CLIENT ONLY. A client never sends one — it has nothing to say about the PC's media
    /// session — and the host has no case for it, so one arriving from a phone falls through to the
    /// handler's unknown-type default and is ignored.
    /// </remarks>
    [JsonPropertyName("mediaState")]
    public Remex.Core.Models.MediaPlaybackState? MediaState { get; init; }

    /// <summary>
    /// A client asking for one cover image, for <see cref="MessageTypes.MediaArtworkRequest"/>
    /// (RemEx-vtorl). Optional addition; no protocolVersion bump.
    /// </summary>
    /// <remarks>
    /// CLIENT TO HOST ONLY, and therefore in no audience table — that table is host → client. It is
    /// pairing-gated by the default-true <c>RequiresPairing</c>, like every other client-originated
    /// type.
    /// </remarks>
    [JsonPropertyName("mediaArtworkRequest")]
    public Remex.Core.Models.MediaArtworkRequest? MediaArtworkRequest { get; init; }

    /// <summary>
    /// One cover image, for <see cref="MessageTypes.MediaArtwork"/> (RemEx-vtorl). Optional
    /// addition; no protocolVersion bump.
    /// </summary>
    [JsonPropertyName("mediaArtwork")]
    public Remex.Core.Models.MediaArtwork? MediaArtwork { get; init; }

    /// <summary>
    /// A phone asking for one small still of the PC screen, for
    /// <see cref="MessageTypes.DesktopPeekRequest"/> (RemEx-xxz5f). Optional addition; no
    /// protocolVersion bump.
    /// </summary>
    [JsonPropertyName("desktopPeekRequest")]
    public Remex.Core.Models.DesktopPeekRequest? DesktopPeekRequest { get; init; }

    /// <summary>
    /// The answer to a peek, for <see cref="MessageTypes.DesktopPeekResponse"/> (RemEx-xxz5f).
    /// Optional addition; no protocolVersion bump.
    /// </summary>
    [JsonPropertyName("desktopPeekResponse")]
    public Remex.Core.Models.DesktopPeekResponse? DesktopPeekResponse { get; init; }

    /// <summary>
    /// A client asking the host to move the playback position, for
    /// <see cref="MessageTypes.MediaSeek"/> (RemEx-vtorl). Optional addition; no protocolVersion
    /// bump.
    /// </summary>
    /// <remarks>
    /// CLIENT TO HOST ONLY, and therefore in no audience table — that table is host → client. Like
    /// <see cref="MediaArtworkRequest"/> it is pairing-gated for free by the default-true
    /// <c>RequiresPairing</c>, which is what a message that reaches into the user's media player
    /// wants.
    /// </remarks>
    [JsonPropertyName("mediaSeek")]
    public Remex.Core.Models.MediaSeekRequest? MediaSeek { get; init; }

    /// <summary>
    /// The phone's palette at one instant, for <see cref="MessageTypes.ThemeSync"/> (RemEx-y06a0.1,
    /// RemEx-sudp8). Optional addition; no protocolVersion bump.
    /// </summary>
    /// <remarks>
    /// CLIENT TO HOST ONLY, and therefore in no audience table — that table is host → client. Like
    /// <see cref="MediaSeek"/> it is pairing-gated for free by the default-true
    /// <c>RequiresPairing</c>. An unpaired sender's own theme is not something the host has any
    /// business adopting.
    /// </remarks>
    [JsonPropertyName("themeSync")]
    public Remex.Core.Models.PhoneThemeSnapshot? ThemeSync { get; init; }

    // ── Routines (RemEx-pp0rt.3, spec §7.2). Optional additions; no protocolVersion bump. ──
    //
    // EVERY SLOT IS LENIENT (LenientRoutinePayloadConverter). A routine payload with a field of the
    // wrong JSON type would otherwise make System.Text.Json throw, MessageSerializer.Deserialize would
    // hand back a null envelope, and PingPongHandler would drop the WHOLE session (spec T18, the
    // PhoneThemeSnapshot lesson). A payload that cannot be read becomes a null slot on a non-null
    // envelope instead, which a handler can answer with a result. Phone -> host: routinesSync,
    // routineStepRequest, routineNotifyAck, routineCancel, routineRunRequest (pairing-gated, no
    // audience entry). Host -> phone: the four routine_* results, reports and notifications, routed
    // by the routine_ prefix forward and declared in MessageAudience.

    [JsonPropertyName("routinesSync")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutinesSyncPayload>))]
    public Remex.Core.Messages.Routines.RoutinesSyncPayload? RoutinesSync { get; init; }

    [JsonPropertyName("routineSyncResult")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineSyncResultPayload>))]
    public Remex.Core.Messages.Routines.RoutineSyncResultPayload? RoutineSyncResult { get; init; }

    [JsonPropertyName("routineStepRequest")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineStepRequestPayload>))]
    public Remex.Core.Messages.Routines.RoutineStepRequestPayload? RoutineStepRequest { get; init; }

    [JsonPropertyName("routineStepResult")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineStepResultPayload>))]
    public Remex.Core.Messages.Routines.RoutineStepResultPayload? RoutineStepResult { get; init; }

    [JsonPropertyName("routineNotify")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineNotifyPayload>))]
    public Remex.Core.Messages.Routines.RoutineNotifyPayload? RoutineNotify { get; init; }

    [JsonPropertyName("routineNotifyAck")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineNotifyAckPayload>))]
    public Remex.Core.Messages.Routines.RoutineNotifyAckPayload? RoutineNotifyAck { get; init; }

    [JsonPropertyName("routineRunReport")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineRunReportPayload>))]
    public Remex.Core.Messages.Routines.RoutineRunReportPayload? RoutineRunReport { get; init; }

    [JsonPropertyName("routineCancel")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineCancelPayload>))]
    public Remex.Core.Messages.Routines.RoutineCancelPayload? RoutineCancel { get; init; }

    [JsonPropertyName("routineRunRequest")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.Routines.RoutineRunRequestPayload>))]
    public Remex.Core.Messages.Routines.RoutineRunRequestPayload? RoutineRunRequest { get; init; }

    // ── Home pinned sensors (RemEx-wqo7a.5). Optional additions; no protocolVersion bump. ──
    //
    // LENIENT FOR THE SAME REASON AS THE ROUTINE SLOTS ABOVE, AND THROUGH THE SAME GENERIC CONVERTER
    // (its name says routine; nothing in it is). "pinned": "yes" or a number in a name list would
    // otherwise null the whole envelope and drop the session (REGRESSION-GUARDS, the
    // PhoneThemeSnapshot lesson); here it nulls this slot only, and the handler drops the message.

    /// <summary>
    /// The PC Home's pinned-sensor list, for <see cref="MessageTypes.HomePinsSync"/> (host → phone).
    /// </summary>
    [JsonPropertyName("homePins")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.HomePinnedSensors>))]
    public Remex.Core.Models.HomePinnedSensors? HomePins { get; init; }

    /// <summary>
    /// One phone-requested pin change, for <see cref="MessageTypes.HomePinsChange"/> (phone → host).
    /// Pairing-gated for free by the default-true <c>RequiresPairing</c>, and in no audience table.
    /// </summary>
    [JsonPropertyName("homePinChange")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.HomePinChange>))]
    public Remex.Core.Models.HomePinChange? HomePinChange { get; init; }

    // PC logs and diagnostics on the phone (RemEx-pp4cm.13). LENIENT like the slots above: a malformed
    // payload nulls its own slot, and the handler answers invalid_request instead of dropping the session.

    /// <summary>
    /// One page request for the PC's captured log, for <see cref="MessageTypes.DiagnosticLogsGet"/>
    /// (phone → host).
    /// </summary>
    [JsonPropertyName("diagnosticLogsRequest")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.DiagnosticLogsRequest>))]
    public Remex.Core.Models.DiagnosticLogsRequest? DiagnosticLogsRequest { get; init; }

    /// <summary>The redacted log page, for <see cref="MessageTypes.DiagnosticLogsResult"/> (host → phone).</summary>
    [JsonPropertyName("diagnosticLogsResponse")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.DiagnosticLogsResponse>))]
    public Remex.Core.Models.DiagnosticLogsResponse? DiagnosticLogsResponse { get; init; }

    /// <summary>The PC's status rows, for <see cref="MessageTypes.DiagnosticSummaryResult"/> (host → phone).</summary>
    [JsonPropertyName("diagnosticSummaryResponse")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.DiagnosticSummaryResponse>))]
    public Remex.Core.Models.DiagnosticSummaryResponse? DiagnosticSummaryResponse { get; init; }

    // ── Phone telemetry alerts (RemEx-pp4cm.12). Optional additions; no protocolVersion bump. ──
    //
    // LENIENT FOR THE SAME REASON AS THE HOME-PINS SLOTS ABOVE: a wrong-typed field (a threshold sent
    // as text, a direction that is not Above or Below) nulls this slot only and the handler drops the
    // message, instead of nulling the envelope and dropping the session.

    /// <summary>The PC's alert rules, for <see cref="MessageTypes.SensorAlertRules"/> (host → phone).</summary>
    [JsonPropertyName("sensorAlertRules")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.SensorAlertRules>))]
    public Remex.Core.Models.SensorAlertRules? SensorAlertRules { get; init; }

    /// <summary>A rule firing, for <see cref="MessageTypes.SensorAlertFired"/> (host → phone).</summary>
    [JsonPropertyName("sensorAlertFired")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.SensorAlertFiredEvent>))]
    public Remex.Core.Models.SensorAlertFiredEvent? SensorAlertFired { get; init; }

    /// <summary>One phone-requested rule, for <see cref="MessageTypes.SensorAlertSet"/> (phone → host).</summary>
    [JsonPropertyName("sensorAlertChange")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.SensorAlertChange>))]
    public Remex.Core.Models.SensorAlertChange? SensorAlertChange { get; init; }

    /// <summary>One phone-requested removal, for <see cref="MessageTypes.SensorAlertRemove"/> (phone → host).</summary>
    [JsonPropertyName("sensorAlertRemoval")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Models.SensorAlertRemoval>))]
    public Remex.Core.Models.SensorAlertRemoval? SensorAlertRemoval { get; init; }

    // ── The phone's screen on the PC (RemEx-lycq5, spec §3.3). Optional additions; no protocolVersion bump. ──
    //
    // LENIENT LIKE THE SLOTS ABOVE: a wrong-typed field nulls its own slot and the handler drops the
    // message, instead of nulling the envelope and dropping the session. Every slot must be declared
    // here even when only Kotlin reads it: HandleDispatchMessage round-trips through this type and drops
    // an undeclared payload in silence.

    /// <summary>For <see cref="MessageTypes.PhoneScreenRequest"/> (host → phone, on <c>/ws</c>).</summary>
    [JsonPropertyName("phoneScreenRequest")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenRequestPayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenRequestPayload? PhoneScreenRequest { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenStop"/> (host → phone, on <c>/ws</c>).</summary>
    [JsonPropertyName("phoneScreenStop")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenStopPayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenStopPayload? PhoneScreenStop { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenOffer"/> (phone → host, on <c>/ws</c>).</summary>
    [JsonPropertyName("phoneScreenOffer")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenOfferPayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenOfferPayload? PhoneScreenOffer { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenResponse"/> (phone → host, on <c>/ws</c>).</summary>
    [JsonPropertyName("phoneScreenResponse")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenResponsePayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenResponsePayload? PhoneScreenResponse { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenState"/> (phone → host, on <c>/ws</c>).</summary>
    [JsonPropertyName("phoneScreenState")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenStatePayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenStatePayload? PhoneScreenState { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenMeta"/> (phone → host, on <c>/ws/phone-screen</c>).</summary>
    [JsonPropertyName("phoneScreenMeta")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenMetaPayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenMetaPayload? PhoneScreenMeta { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenKeyframe"/> (host → phone, on <c>/ws/phone-screen</c>).</summary>
    [JsonPropertyName("phoneScreenKeyframe")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenKeyframePayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenKeyframePayload? PhoneScreenKeyframe { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenTune"/> (host → phone, on <c>/ws/phone-screen</c>).</summary>
    [JsonPropertyName("phoneScreenTune")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenTunePayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenTunePayload? PhoneScreenTune { get; init; }

    /// <summary>For <see cref="MessageTypes.PhoneScreenInput"/> (host → phone, on <c>/ws/phone-screen</c>).</summary>
    [JsonPropertyName("phoneScreenInput")]
    [JsonConverter(typeof(Remex.Core.Messages.Routines.LenientRoutinePayloadConverter<Remex.Core.Messages.PhoneScreen.PhoneScreenInputPayload>))]
    public Remex.Core.Messages.PhoneScreen.PhoneScreenInputPayload? PhoneScreenInput { get; init; }
}

/// <summary>
/// Well-known message type constants.
/// </summary>
/// <remarks>
/// <para>
/// These strings ARE the wire protocol. Each is the snake_case form of its
/// <see cref="RemexMessage"/> payload slot, so the constants are left individually undocumented:
/// the name and the value are the same word, and a per-constant summary could only repeat it.
/// </para>
/// <para>
/// Two things are worth knowing before adding one. Changing an existing value silently breaks every
/// shipped client, because a peer ignores types it does not recognise rather than reporting an
/// error. And the Android client builds some of its JSON by hand in Kotlin, so a type can exist as a
/// literal on the phone with no constant here — the parity test
/// <c>EveryMessageTypeAndroidSends_HasAMatchingConstant</c> exists because exactly that drift once
/// shipped, and it also matters for authorisation, since loopback-only gating matches on CONSTANTS
/// and cannot gate a hand-built literal at all.
/// </para>
/// </remarks>
public static class MessageTypes
{
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string Telemetry = "telemetry";
    /// <summary>
    /// Client → host: stop pushing <see cref="Telemetry"/> to THIS connection until
    /// <see cref="TelemetryResume"/> arrives (perf audit P0-5). Sent by the phone when it goes to the
    /// background, so the host stops sending a 60-100 KB envelope every second to a pocket. Scoped to
    /// the sending socket: every other client keeps its stream, and a new connection always starts
    /// unpaused. Additive; a host that predates it ignores the type and simply keeps streaming.
    /// </summary>
    public const string TelemetryPause = "telemetry_pause";
    /// <summary>
    /// Client → host: undo <see cref="TelemetryPause"/>. The host sends the current sample straight
    /// away rather than waiting for the next tick.
    /// </summary>
    public const string TelemetryResume = "telemetry_resume";
    public const string Command = "command";
    public const string CommandResponse = "command_response";
    public const string LauncherSync = "launcher_sync";
    public const string LauncherAdd = "launcher_add";
    public const string LauncherRemove = "launcher_remove";
    /// <summary>
    /// Client → host: re-send the current launcher allowlist. A pure read, so unlike the three
    /// mutating launcher types it is NOT loopback-gated (see <c>PingPongHandler.RequiresLoopback</c>).
    /// The host replies with <see cref="LauncherSync"/>.
    /// </summary>
    /// <remarks>
    /// Existed only as a hand-built literal on the Android side with no constant and no host case,
    /// so every Refresh tap fell through to the handler's "Unknown message type" default and the
    /// phone sat on its spinner until a 5s client-side safety net expired (RemEx-vpxx).
    /// </remarks>
    public const string LauncherSyncRequest = "launcher_sync_request";
    public const string ProcessListRequest = "process_list_request";
    public const string ProcessListSync = "process_list_sync";
    public const string HostInfo = "host_info";
    public const string DesktopStart = "desktop_start";
    public const string DesktopStop = "desktop_stop";
    public const string DesktopInput = "desktop_input";
    public const string DesktopConfig = "desktop_config";
    public const string DesktopMeta = "desktop_meta";
    public const string DesktopError = "desktop_error";
    public const string DesktopDisplayQuery = "desktop_display_query";
    public const string DesktopDisplayList = "desktop_display_list";
    public const string DesktopTargetSwitch = "desktop_target_switch";
    /// <summary>High-rate pointer/stylus batch from Android to host (Stage 3).</summary>
    public const string DesktopPointerBatch = "desktop_pointer_batch";
    /// <summary>Stream surface descriptor from host to client (Stage 3).</summary>
    public const string DesktopStreamDescriptor = "desktop_stream_descriptor";
    public const string DesktopCursorState = "desktop_cursor_state";
    public const string DesktopCursorShape = "desktop_cursor_shape";
    public const string DesktopWindowQuery = "desktop_window_query";
    public const string DesktopWindowAction = "desktop_window_action";
    public const string DesktopWindowResult = "desktop_window_result";
    /// <summary>Client-to-host request for an on-demand keyframe (IDR) after decoder desync (RD-2).</summary>
    public const string DesktopKeyframeRequest = "desktop_keyframe_request";
    /// <summary>
    /// Client → host: user-initiated request to re-arm and retry the desktop input permission after a
    /// declined portal prompt (RemEx-5bwpv). No payload. Additive and backward-compatible: the
    /// streaming switch that dispatches these has no default case, so an old host silently ignores an
    /// unrecognized type, and an old phone never sends this one. No <c>protocolVersion</c> bump.
    /// </summary>
    public const string DesktopInputPermissionRetry = "desktop_input_permission_retry";

    // ── 2.0 Pairing ──
    public const string PairingRequest = "pairing_request";
    public const string PairingResponse = "pairing_response";
    public const string PairingComplete = "pairing_complete";
    public const string PairingError = "pairing_error";
    /// <summary>Host → client reconnect challenge (proof-of-possession nonce).</summary>
    public const string ReconnectChallenge = "reconnect_challenge";
    /// <summary>Client → host reconnect proof (HMAC over the challenge nonce).</summary>
    public const string ReconnectProof = "reconnect_proof";
    /// <summary>
    /// Host → client acknowledgement that a <see cref="ReconnectProof"/> verified and the control
    /// socket is now paired. Sent on success only; the failure path stays silent. This is the phone's
    /// cue to start pairing-gated sends such as <see cref="ThemeSync"/> — bare WebSocket open is not,
    /// because the host rejects anything gated until the proof lands (RemEx-0vpw5). An old phone has no
    /// case for it and ignores the frame; no <c>protocolVersion</c> bump.
    /// </summary>
    public const string ReconnectResult = "reconnect_result";
    /// <summary>
    /// Client → host request to relay the active pairing PIN over the pairing <c>/ws</c> socket
    /// (ASI-compliant replacement for the trust-all HTTP auto-fetch). Gated host-side by
    /// <c>TransportTrust.IsTrustedForPinAutoFetch</c>; can only relay an already-active PIN.
    /// </summary>
    public const string PairingPinRequest = "pairing_pin_request";
    /// <summary>Host → client response carrying the active PIN (or null payload when denied/absent).</summary>
    public const string PairingPinResponse = "pairing_pin_response";

    // ── 2.0 File Transfer ──
    public const string FileTransferStart = "file_transfer_start";
    public const string FileTransferChunk = "file_transfer_chunk";
    public const string FileTransferEnd = "file_transfer_end";
    public const string FileTransferCancel = "file_transfer_cancel";
    public const string FileTransferProgress = "file_transfer_progress";
    public const string FileRootsRequest = "file_roots_request";
    public const string FileRootsResponse = "file_roots_response";
    public const string FileBrowseRequest = "file_browse_request";
    public const string FileBrowseResponse = "file_browse_response";
    public const string FileManageRequest = "file_manage_request";
    public const string FileManageResponse = "file_manage_response";
    public const string FileHashRequest = "file_hash_request";
    public const string FileHashResponse = "file_hash_response";
    public const string FileRootManageRequest = "file_root_manage_request";
    public const string FileRootManageResponse = "file_root_manage_response";

    // ── 2.1 File Sharing Overhaul (protocolVersion 3) ──
    // v3 transfer negotiation (replaces base64 start/chunk/end for v3 peers).
    public const string FileTransferOffer = "file_transfer_offer";
    public const string FileTransferReady = "file_transfer_ready";
    public const string FileTransferComplete = "file_transfer_complete";
    public const string FileTransferResult = "file_transfer_result";
    public const string FileTransferControl = "file_transfer_control";
    // Browse / metadata.
    public const string FileVolumesRequest = "file_volumes_request";
    public const string FileVolumesResponse = "file_volumes_response";
    public const string FileSearchRequest = "file_search_request";
    public const string FileSearchResponse = "file_search_response";
    public const string FileManifestRequest = "file_manifest_request";
    public const string FileManifestResponse = "file_manifest_response";
    public const string FileMetadataRequest = "file_metadata_request";
    public const string FileMetadataResponse = "file_metadata_response";
    public const string FileThumbnailRequest = "file_thumbnail_request";
    public const string FileThumbnailResponse = "file_thumbnail_response";
    // Live preview (2026-10-08 redesign): a bounded byte range of one file.
    public const string FileReadRangeRequest = "file_read_range_request";
    public const string FileReadRangeResponse = "file_read_range_response";
    // Consent / push.
    public const string FileConsentRequest = "file_consent_request";
    public const string FileConsentResponse = "file_consent_response";
    public const string FilePushOffer = "file_push_offer";
    public const string FilePushResponse = "file_push_response";

    // ── 2.5 Clipboard ──
    // Additive and optional: a peer that does not know these ignores them, so no ProtocolVersion
    // bump. clipboard_push is CLIENT -> HOST and lands in the host's own dispatcher, so unlike a
    // host -> client type it needs no JNI routing to arrive (RemEx-hgqs; the fetch direction, which
    // does, is RemEx-ci98m).
    public const string ClipboardPush = "clipboard_push";

    // The fetch direction (RemEx-ci98m). clipboard_content is HOST -> CLIENT and therefore only
    // reaches the Android app if AndroidNativeExports.OnNativeMessageReceived routes it - see the
    // clipboard_ prefix forward there, and the guard that keeps it honest.
    public const string ClipboardRequest = "clipboard_request";
    public const string ClipboardContent = "clipboard_content";

    // The push's answer (RemEx-s1ay7). clipboard_ prefixed, so the router carries it with no new
    // wiring at all - which is the payoff of forwarding the family by prefix rather than by name.
    public const string ClipboardPushResult = "clipboard_push_result";

    /// <summary>
    /// What the PC is playing, HOST -> CLIENT (RemEx-xx6xf).
    /// </summary>
    /// <remarks>
    /// UNPREFIXED AND THEREFORE NOT CARRIED BY ANY OF THE FAMILY FORWARDS. The <c>file_</c> and
    /// <c>clipboard_</c> prefixes each get a whole family routed to a callback in
    /// <c>AndroidNativeExports.OnNativeMessageReceived</c>; this one is a single type and needs its
    /// own line there. That is the RemEx-y6x6 shape exactly — a host that sends correctly and a phone
    /// that never hears, with a successful send on one side and silence on the other — so the routing
    /// has its own guard rather than being left to a reviewer to notice.
    /// </remarks>
    public const string MediaState = "media_state";

    /// <summary>
    /// A client asking for one cover image by id, CLIENT -> HOST (RemEx-vtorl).
    /// </summary>
    /// <remarks>
    /// The only client-originated member of this family. It reaches the host through the ordinary
    /// inbound handler and needs no audience entry, because <c>MessageAudience.HostToClient</c>
    /// describes the other direction.
    /// </remarks>
    public const string MediaArtworkRequest = "media_artwork_request";

    /// <summary>
    /// One cover image, HOST -> CLIENT (RemEx-vtorl).
    /// </summary>
    /// <remarks>
    /// UNPREFIXED, EXACTLY LIKE <see cref="MediaState"/>, AND SO IT NEEDS ITS OWN LINE IN
    /// <c>AndroidNativeExports.OnNativeMessageReceived</c>. It is worth repeating rather than
    /// cross-referencing because this is the failure that costs the most to diagnose here: the phone
    /// asked, the host answered, the send succeeded, and the cover never appeared — with nothing in
    /// either log to say the reply was dropped one layer above the socket. The audience guard is what
    /// makes that impossible to ship.
    /// </remarks>
    public const string MediaArtwork = "media_artwork";

    /// <summary>
    /// A phone asking for one small still of the PC screen, CLIENT -> HOST (RemEx-xxz5f).
    /// Pairing-gated; needs no audience entry.
    /// </summary>
    public const string DesktopPeekRequest = "desktop_peek_request";

    /// <summary>
    /// The answer to a peek, HOST -> CLIENT (RemEx-xxz5f).
    /// </summary>
    /// <remarks>
    /// Unprefixed, so it needs its own line in <c>AndroidNativeExports.OnNativeMessageReceived</c>,
    /// exactly like <see cref="MediaArtwork"/>.
    /// </remarks>
    public const string DesktopPeekResponse = "desktop_peek_response";

    /// <summary>
    /// A client asking the host to move the playback position, CLIENT -> HOST (RemEx-vtorl).
    /// </summary>
    /// <remarks>
    /// The second client-originated member of this family, and like
    /// <see cref="MediaArtworkRequest"/> it needs no audience entry, because
    /// <c>MessageAudience.HostToClient</c> describes the other direction. It also needs no line in
    /// <c>AndroidNativeExports.OnNativeMessageReceived</c>: nothing comes back under this type. The
    /// answer is the next <c>media_state</c>, which the phone is already listening for.
    /// </remarks>
    public const string MediaSeek = "media_seek";

    /// <summary>
    /// The phone's palette at one instant, CLIENT -> HOST (RemEx-y06a0.1, blocker of RemEx-sudp8).
    /// </summary>
    /// <remarks>
    /// NOTHING IS SENT BACK, like <see cref="MediaSeek"/>: the host stores the snapshot and the
    /// desktop's Personalize sheet reads it straight from <c>IPhoneThemeSnapshotStore</c>, so there
    /// is no reply to route and no JNI concern on the way back to Android.
    /// </remarks>
    public const string ThemeSync = "theme_sync";

    // ── Routines (RemEx-pp0rt.3, spec §7.1) ──
    //
    // NAMING RULE: every HOST -> PHONE type starts with "routine_", so the single prefix forward in
    // AndroidNativeExports.OnNativeMessageReceived carries all of them. routines_sync is the locked
    // phone -> host id and never needs routing; that is why its reply is routine_sync_result and not
    // routines_sync_result. Do not add a host -> phone routines type outside the prefix.

    /// <summary>Phone -> host: this phone's full PC-run routine set for this PC (§7.3.1).</summary>
    public const string RoutinesSync = "routines_sync";

    /// <summary>Host -> phone: per-routine accept/reject plus host routine state (§7.3.2).</summary>
    public const string RoutineSyncResult = "routine_sync_result";

    /// <summary>Phone -> host: execute one host-side step of a phone-run routine (§7.3.3).</summary>
    public const string RoutineStepRequest = "routine_step_request";

    /// <summary>Host -> phone: the outcome of a <see cref="RoutineStepRequest"/> (§7.3.4).</summary>
    public const string RoutineStepResult = "routine_step_result";

    /// <summary>Host -> phone: a notify(phone) step or a countdown heads-up (§7.3.5).</summary>
    public const string RoutineNotify = "routine_notify";

    /// <summary>Phone -> host: dequeues delivered <see cref="RoutineNotify"/> ids (§7.3.5).</summary>
    public const string RoutineNotifyAck = "routine_notify_ack";

    /// <summary>Host -> phone: host run history pages and live run progress (§7.3.6).</summary>
    public const string RoutineRunReport = "routine_run_report";

    /// <summary>Phone -> host: cancel a countdown or run this phone owns (§7.3.7).</summary>
    public const string RoutineCancel = "routine_cancel";

    /// <summary>Phone -> host: run or test one of this phone's stored PC-run routines (§7.3.8).</summary>
    public const string RoutineRunRequest = "routine_run_request";

    // ── Home pinned sensors (RemEx-wqo7a.5) ──
    //
    // NAMING RULE, LIKE routine_ ABOVE: every HOST -> PHONE type starts with "home_pins_", so the single
    // prefix forward in AndroidNativeExports.OnNativeMessageReceived carries all of them to
    // RemexCallback.onHomePinsMessage. The phone -> host type matches the prefix too and never arrives
    // on the phone side. Do not add a host -> phone home-pins type outside the prefix.

    /// <summary>
    /// Host -> phone: the PC Home's pinned and pinnable sensor names, sent on attach and on every
    /// change. The phone replaces its state with it.
    /// </summary>
    public const string HomePinsSync = "home_pins_sync";

    /// <summary>
    /// Phone -> host: pin or unpin ONE sensor. Never a whole list; the reply is the next
    /// <see cref="HomePinsSync"/>.
    /// </summary>
    public const string HomePinsChange = "home_pins_change";

    // ── PC logs and diagnostics on the phone (RemEx-pp4cm.13) ──
    //
    // NAMING RULE, LIKE routine_ AND home_pins_ ABOVE: every HOST -> PHONE type starts with
    // "diagnostic_", so the single prefix forward in AndroidNativeExports.OnNativeMessageReceived carries
    // all of them to RemexCallback.onDiagnosticMessage. The two phone -> host requests match the prefix
    // too and never arrive on the phone side. Do not add a host -> phone diagnostics type outside it.

    /// <summary>
    /// Phone -> host: one page of the PC's captured log (read-only). Answered with
    /// <see cref="DiagnosticLogsResult"/>, echoing the correlation id.
    /// </summary>
    public const string DiagnosticLogsGet = "diagnostic_logs_get";

    /// <summary>Host -> phone: the redacted page of log entries.</summary>
    public const string DiagnosticLogsResult = "diagnostic_logs_result";

    /// <summary>
    /// Phone -> host: the PC's status rows (read-only). Carries no payload. Answered with
    /// <see cref="DiagnosticSummaryResult"/>.
    /// </summary>
    public const string DiagnosticSummaryGet = "diagnostic_summary_get";

    /// <summary>Host -> phone: the PC's status rows.</summary>
    public const string DiagnosticSummaryResult = "diagnostic_summary_result";

    // ── Phone telemetry alerts (RemEx-pp4cm.12) ──
    //
    // NAMING RULE, LIKE home_pins_ ABOVE: every HOST -> PHONE type starts with "sensor_alert_", so the
    // single prefix forward in AndroidNativeExports.OnNativeMessageReceived carries all of them to
    // RemexCallback.onSensorAlertMessage. The phone -> host set / remove types match the prefix too and
    // never arrive on the phone side; sensor_alerts_get does not match it and is never routed there.
    // Do not add a host -> phone sensor-alert type outside the prefix.

    /// <summary>Host -> phone: a rule just fired on the PC. Sent only when the PC itself notifies.</summary>
    public const string SensorAlertFired = "sensor_alert_fired";

    /// <summary>
    /// Host -> phone: the PC's whole rule list. The reply to <see cref="SensorAlertsGet"/>,
    /// <see cref="SensorAlertSet"/> and <see cref="SensorAlertRemove"/>, accepted or refused, and
    /// pushed whenever the PC's rules change by any other route.
    /// </summary>
    public const string SensorAlertRules = "sensor_alert_rules";

    /// <summary>Phone -> host: send me the rule list. The reply is <see cref="SensorAlertRules"/>.</summary>
    public const string SensorAlertsGet = "sensor_alerts_get";

    /// <summary>Phone -> host: add a rule, or replace the sensor's existing one. The reply is <see cref="SensorAlertRules"/>.</summary>
    public const string SensorAlertSet = "sensor_alert_set";

    /// <summary>Phone -> host: remove a sensor's rule. The reply is <see cref="SensorAlertRules"/>.</summary>
    public const string SensorAlertRemove = "sensor_alert_remove";

    // ── The phone's screen on the PC (RemEx-lycq5, spec §3.3) ──
    //
    // NAMING RULE, LIKE sensor_alert_ ABOVE: every type starts with "phone_screen_", so the single prefix
    // forward in AndroidNativeExports.OnNativeMessageReceived carries the host -> phone ones on /ws to
    // RemexCallback.onPhoneScreenMessage. Do not add a phone-screen type outside the prefix.

    /// <summary>Host -> phone on /ws: share your screen. The phone answers <see cref="PhoneScreenResponse"/>.</summary>
    public const string PhoneScreenRequest = "phone_screen_request";

    /// <summary>Host -> phone on /ws: stop sharing.</summary>
    public const string PhoneScreenStop = "phone_screen_stop";

    /// <summary>Phone -> host on /ws: the owner started sharing from the phone. The PC answers with a <see cref="PhoneScreenRequest"/>.</summary>
    public const string PhoneScreenOffer = "phone_screen_offer";

    /// <summary>Phone -> host on /ws: the answer to <see cref="PhoneScreenRequest"/>.</summary>
    public const string PhoneScreenResponse = "phone_screen_response";

    /// <summary>Phone -> host on /ws: the session started or stopped.</summary>
    public const string PhoneScreenState = "phone_screen_state";

    /// <summary>Phone -> host on /ws/phone-screen: stream size and settings, before the first frame and on every change.</summary>
    public const string PhoneScreenMeta = "phone_screen_meta";

    /// <summary>Host -> phone on /ws/phone-screen: send a keyframe now.</summary>
    public const string PhoneScreenKeyframe = "phone_screen_keyframe";

    /// <summary>Host -> phone on /ws/phone-screen: change frame rate and bitrate (glance mode).</summary>
    public const string PhoneScreenTune = "phone_screen_tune";

    /// <summary>Host -> phone on /ws/phone-screen: one tap, gesture, key or piece of text. Sent only while the phone reports control.</summary>
    public const string PhoneScreenInput = "phone_screen_input";
}
