package com.clindsay94.remex.service

import android.util.Base64
import java.util.Base64 as JavaBase64
import java.io.File
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import org.json.JSONArray
import org.json.JSONObject

/**
 * Why an incoming push could not be received, for somebody who is owed an explanation (RemEx-gipu).
 *
 * A reason code rather than a sentence, because [FileHostHandler] is pure logic over injected seams
 * and has no Context: turning this into something a person reads is the Android layer's job, and
 * prose here would be untranslated English in eight of the nine languages.
 *
 * **ONLY RAISED WHERE A GRANT FOR THAT TRANSFER ID EXISTS.** That is the line, and it is narrower
 * than "after a tap": on a device that remembered an earlier answer, `requestConsent` grants without
 * prompting, so nobody taps anything and a refusal is still worth reporting. What the line does
 * guarantee is that this device minted the id after deciding to accept, so an offer under an id
 * nobody granted — the forged case — stays silent. Notifying there would let a paired PC post silent
 * notifications on somebody's phone at will, by inventing ids.
 *
 * That protection is real but partial: on an auto-accept device a hostile PC can still drive
 * [NoWritableSharedFolder] in a loop with no interaction, which is why the reporting side dedupes.
 */
enum class PushRefusal {
    /** Nothing writable is shared, so there is nowhere to put the file. The user can fix this. */
    NoWritableSharedFolder,

    /**
     * The offer named a different file than the grant it used.
     *
     * NOT the forged case — a grant for this id exists, so this device did accept something under it.
     * The user agreed to receive one file and the PC negotiated another (RemEx-tutz), which from their
     * side looks like the file they approved simply never arriving.
     */
    OfferedFileDiffers,

    /** A name containing a path separator, which this device cannot file under. Not user-fixable. */
    UnusableFileName,

    /** The folder this device picked went away or turned read-only. Re-sharing it fixes this. */
    DestinationUnavailable,

    /**
     * The bytes arrived but could not be committed — incomplete, hash mismatch, or the destination
     * file could not be created. The remedy is the same in every case: ask the PC to send it again.
     */
    CouldNotBeSaved,

    /**
     * This device could not open the binary channel the transfer needs, so it refused the offer.
     *
     * Distinct from [CouldNotBeSaved], which is scoped to "the bytes arrived and could not be
     * committed" — here nothing arrived at all, and the remedy is different: try again, and re-pair
     * if it persists, since a missing SPKI pin is one of the three causes. The user is owed this one
     * as much as any other push refusal: they answered a prompt, and without it the file they
     * approved simply never appears (RemEx-iq484).
     */
    ChannelUnavailable,
}

/**
 * Which shared folder a pushed file goes into, or null when nothing writable is shared (RemEx-h1p5).
 *
 * Top-level and pure so the choice can be tested without a handler, a socket or a filesystem — it is
 * the whole decision, and everything around it is plumbing.
 *
 * **FIRST WRITABLE, AND THE ORDER IS NOT A GUARANTEE — REVIEW CAUGHT THIS BEING CLAIMED AS ONE.**
 * Today the list arrives in the order folders were shared, but only incidentally: the underlying
 * store is a DataStore `Set<String>` (`SettingsManager.sharedFolderUrisFlow`) with no ordering
 * contract, preserved by `Set.plus` happening to return a LinkedHashSet. It also genuinely moves —
 * `sharedRoots()` drops any root it can no longer read, so unmounting the card holding the first
 * shared folder shifts the destination to the next one with nothing said to anybody.
 *
 * So this is "wherever the provider puts first", which is stable enough to ship and not stable enough
 * to promise. Giving the user an explicit "save incoming files here" choice is RemEx-pwkc's business
 * and would replace this rule outright.
 *
 * Read-only roots are skipped rather than tried and failed: `sharedRoots()` admits a root on
 * `canRead` alone, so a readable-but-unwritable share is a real entry in this list, and offering to
 * receive into one produces a refusal after the user has already agreed to the transfer.
 */
internal fun pushDestinationRoot(roots: List<RootDescriptor>): String? =
    roots.firstOrNull { it.isWritable && it.rootId.isNotBlank() }?.rootId

/**
 * What the PC is told when it asks to change files and the person has not allowed it (RemEx-fgmne).
 * Written for a person, because the PC shows it as written: it says what to turn on and where.
 */
internal const val PC_CHANGES_OFF_MESSAGE =
    "Your phone isn't letting your PC change files. In RemEx on the phone, open Settings, go to Access from your PC, and turn on Let your PC change files."

/**
 * What the PC is told when it names a shared folder itself as the thing to delete, rename, move or copy.
 * The folder the person chose to share is theirs to remove, on the phone, and never a "file in it".
 */
internal const val SHARED_FOLDER_ITSELF_MESSAGE =
    "That is the shared folder itself, so it can't be changed from your PC. Remove it from Access from your PC on the phone instead."

/** What the PC is told when it asks to read or hash something that is not a readable file in a shared folder. */
internal const val READ_NOT_A_FILE_MESSAGE = "That file isn't in a folder this phone shares, or it can't be read."

/** What the PC is told when a read or hash fails part-way. Detail goes to the phone's own log only. */
internal const val READ_FAILED_MESSAGE = "The phone couldn't read that file. Check it is not in use, then try again."

/**
 * At most this many range reads run at once on the phone, and at most [HASH_CONCURRENCY] hashes. A live tail
 * polls every two seconds; against a slow, pipe-only provider an unbounded host would stack reads up on the IO
 * pool faster than they finish. Requests past the cap wait their turn rather than being refused.
 */
internal const val READ_CONCURRENCY = 2

/** See [READ_CONCURRENCY]. One, because a second hash of a large file only slows the first. */
internal const val HASH_CONCURRENCY = 1

/**
 * What the PC is told when a change failed for a reason the phone keeps to itself. A SAF provider's
 * exception text can hold an absolute path or a content URI, so it is logged on the phone and never sent.
 */
internal const val MANAGE_FAILED_MESSAGE = "That couldn't be done on the phone. Check the file is not in use, then try again."

/** A file copy or upload would replace a folder of the same name, whose whole tree a delete would take. */
internal const val FOLDER_IN_THE_WAY_MESSAGE = "A folder with that name already exists, so nothing was changed."

/**
 * What the PC is told when it tries to change files through the whole-device view. Only the folders the
 * person shared by name are ever writable from the PC; the whole-device view is for browsing, because a
 * delete there could take Download or DCIM with it (RemEx-fgmne review).
 */
internal const val FULL_BROWSE_READ_ONLY_MESSAGE =
    "Whole-device browsing is read-only from your PC. To change files in a folder, share that folder in Access from your PC."

/** How much of a file a copy reads and writes between checks for cancellation. */
internal const val COPY_CHUNK_BYTES = 64 * 1024

/** Sends a control-plane JSON envelope to the peer over the native `/ws` socket. */
fun interface ControlMessageSender {
    fun send(json: String)
}

/** Mutates the served device's shared-root set (suspend: backed by DataStore in production). */
interface RootMutator {
    suspend fun removeRoot(rootId: String): Boolean

    suspend fun addRoot(sourceRootId: String, sourceRelativePath: String?): Boolean
}

/**
 * Capacity for [FileHostHandler.HostSendSession.ackSignal] (RemEx-3uv7s). **MUST STAY
 * [Channel.CONFLATED]** — see that field's KDoc for why a rendezvous buffer silently drops an ack.
 *
 * Pulled out to one named constant, rather than left as a literal on the field, so [awaitAck]'s
 * direct coverage test can build its probe channel against the SAME value production uses. A test
 * that typed `Channel.CONFLATED` again itself would go on passing forever if this constant were
 * ever flipped to [Channel.RENDEZVOUS] — the test's channel and production's would simply have
 * quietly diverged.
 *
 * That coverage test pins the CONSTANT, not the call site — typing `Channel<Unit>(Channel.RENDEZVOUS)`
 * directly where `HostSendSession.ackSignal` is built would bypass this constant entirely and leave
 * the whole suite green while a real transfer freezes mid-file. `FileHostHandlerTest`'s
 * `ackSignal_isBuiltFromTheCapacityConstant_notALiteral` source-scans for that construction site and
 * fails on anything but this constant appearing there — see `docs/REGRESSION-GUARDS.md`.
 */
internal const val ACK_SIGNAL_CAPACITY = Channel.CONFLATED

/**
 * Parks until [conditionMet] holds, re-checking it after every token drained from [ackSignal].
 * Identical in behaviour to the inlined `while (!conditionMet()) ackSignal.receive()` it replaces
 * at both [FileHostHandler.HostSendSession] wait sites (backpressure and the completion drain) —
 * this is a refactor for testability, not a change to the wait itself (RemEx-3uv7s).
 *
 * Extracted as a free function taking the channel, rather than left as a method on the session,
 * specifically so the "ack arrives with nobody parked in receive()" race described on
 * [FileHostHandler.HostSendSession.ackSignal] can be driven directly and synchronously in a test:
 * build a channel with [ACK_SIGNAL_CAPACITY], call `trySend` on it BEFORE calling this function —
 * that ordering IS the race, a token delivered before anyone is waiting — and confirm the token
 * survives rather than being dropped. See
 * `ackSignalGap_conflatedDoesNotLoseATokenThatArrivesBeforeAnyoneParks` in FileHostHandlerTest.kt,
 * which used to be a documented, measured gap (RemEx-68wwl) rather than an oversight; it is
 * covered now.
 */
internal suspend fun awaitAck(ackSignal: Channel<Unit>, conditionMet: () -> Boolean) {
    while (!conditionMet()) {
        ackSignal.receive()
    }
}

/**
 * Testable core of the Android host mirror (plan WP6). Handles every PC-initiated file op against the
 * served device's SAF roots — browse, roots, manage (delete/rename/copy/move/mkdir),
 * **file_root_manage_request** (previously unhandled — the parity gap), volumes, search, metadata,
 * thumbnail, consent — plus the v3 transfer negotiation and bidirectional binary frames on the shared
 * `/ws/files` socket.
 *
 * Every JSON type-string and field name mirrors `remex.core` (RemexMessage / FileTransferMessages)
 * VERBATIM. This class is pure logic over injected seams ([FileSystemFacade], [ControlMessageSender],
 * [FileFrameChannel], [RootMutator]) so it can be unit-tested against fakes; the Android wiring lives
 * in [AndroidFileTransferHost].
 */
class FileHostHandler(
    private val facade: FileSystemFacade,
    private val rootsProvider: SharedRootsProvider,
    private val sender: ControlMessageSender,
    private val channel: FileFrameChannel,
    private val rootMutator: RootMutator,
    private val stagingDir: File,
    private val scope: CoroutineScope,
    /**
     * Which PUSH transfer ids the user actually consented to. Defaulted so existing call sites and
     * tests that never exercise push keep working; AndroidFileTransferHost passes the shared one.
     */
    private val pushConsent: PushConsentRegistry = PushConsentRegistry(),
    /**
     * Told when a push the user accepted cannot be received, so somebody can be shown why
     * (RemEx-gipu). Defaulted to a no-op so the existing tests and call sites are unaffected;
     * [AndroidFileTransferHost] supplies the real one.
     */
    private val onPushRefused: (PushRefusal) -> Unit = {},
    /**
     * Told when a pushed file has actually landed, so somebody can be shown that it did (RemEx-pwkc).
     *
     * The second argument is a `content://` URI for the saved file, or null when the destination has
     * none — it is what makes Open and Share possible, and without it the notification can only say
     * that something arrived.
     */
    private val onPushReceived: (fileName: String, contentUri: String?) -> Unit = { _, _ -> },
    /**
     * How many bytes may be outstanding unacked before the send loop stops reading (RemEx-68wwl).
     *
     * A TEST SEAM. It adopts the PATTERN recorded on the C# side's
     * `TransferSessionManager.MaxTransferBytes` — a const made injectable so a guard gets coverage,
     * because one that never goes red "is exactly how a guard like this gets deleted by a tidy-up".
     *
     * **IT IS NOT THE COUNTERPART OF THAT PROPERTY, AND SAYING SO WOULD BE WORSE THAN SAYING
     * NOTHING** (review). `MaxTransferBytes` is the 5 GB RECEIVE-side total-transfer ceiling
     * (`TransferSessionManager.cs:67`, applied at `:201`); it has nothing to do with backpressure.
     * The C# BACKPRESSURE loop has the same shape now: an injectable init-only seam,
     * `MaxUnackedBytes` (`TransferSessionManager.cs:90`), compared against in `StreamSenderAsync`
     * at `TransferSessionManager.cs:1337` and covered by `HostSendBackpressureTests` (RemEx-xefvb).
     * `FileTransferEngine.runUpload`'s upload-path loop is covered the same way, via the
     * `UploadSendLoop` collaborator (RemEx-yi7id).
     *
     * Defaulted, so production and every existing call site are unchanged.
     *
     * **MUST EXCEED THE PEER'S ACK INTERVAL.** The PC acks only on `Final || committed - lastAcked
     * >= AckIntervalBytes` (4 MB), so a cap below that against a real peer deadlocks in silence: the
     * sender parks here, the receiver has less buffered than its interval and nothing final, and
     * neither moves. A value under 4 MB is valid ONLY against a fake that acks by hand, which is
     * what the tests do. Deliberately not a `require` — that would reject the tests' cap of 100.
     *
     * What it guards is real: this is the only thing stopping a sender from queueing an unbounded
     * amount of unacked data into a peer that has stopped reading. It is NOT the completion drain —
     * see docs/REGRESSION-GUARDS.md, which exists partly because those two were once confused.
     */
    private val maxUnackedBytes: Long = FileTransferLimits.MAX_UNACKED_BYTES.toLong(),
) {
    private val receiveSessions = ConcurrentHashMap<String, HostReceiveSession>()
    private val sendSessions = ConcurrentHashMap<String, HostSendSession>()

    /**
     * Hands a refusal to whoever can show it, without letting that get in the way of the protocol.
     *
     * **LAUNCHED, NOT CALLED INLINE, AND REVIEW CAUGHT THE VERSION THAT WAS.** The reporter ends in a
     * `NotificationManagerCompat.notify` — a synchronous binder call that can throw. Called inline
     * before `sendReady`, a throw would skip the decline entirely: the PC would hear nothing, sit out
     * its thirty-second deadline and log "the peer never acknowledged", turning a clean refusal into
     * a hang. In the method whose whole purpose is removing unexplained silence.
     *
     * Dispatching also keeps it off the inbound control-message collector, which this file already
     * requires of anything slow — the consent prompt is launched for exactly that reason.
     */
    private fun reportRefusal(refusal: PushRefusal) {
        scope.launch { onPushRefused(refusal) }
    }

    /** Dispatches one inbound control-plane message. Returns true if this handler consumed it. */
    suspend fun handleControlMessage(json: String): Boolean {
        val obj =
            try {
                JSONObject(json)
            } catch (e: Exception) {
                return false
            }
        return when (obj.optString("type")) {
            "file_roots_request" -> { handleRootsRequest(); true }
            "file_browse_request" -> { handleBrowse(obj.optJSONObject("fileBrowseRequest")); true }
            "file_manage_request" -> { handleManage(obj.optJSONObject("fileManageRequest")); true }
            "file_root_manage_request" -> {
                handleRootManage(obj.optJSONObject("fileRootManageRequest")); true
            }
            "file_volumes_request" -> { handleVolumes(obj.optJSONObject("fileVolumesRequest")); true }
            "file_search_request" -> { handleSearch(obj.optJSONObject("fileSearchRequest")); true }
            "file_manifest_request" -> { handleManifest(obj.optJSONObject("fileManifestRequest")); true }
            "file_metadata_request" -> { handleMetadata(obj.optJSONObject("fileMetadataRequest")); true }
            "file_thumbnail_request" -> { handleThumbnail(obj.optJSONObject("fileThumbnailRequest")); true }
            "file_read_range_request" -> { handleReadRange(obj.optJSONObject("fileReadRangeRequest")); true }
            "file_hash_request" -> { handleHash(obj.optJSONObject("fileHashRequest")); true }
            "file_transfer_offer" -> { handleOffer(obj.optJSONObject("fileTransferOffer")); true }
            "file_transfer_complete" -> { handleComplete(obj.optJSONObject("fileTransferComplete")); true }
            "file_transfer_control" -> { handleControl(obj.optJSONObject("fileTransferControl")); true }
            "file_transfer_result" -> { handleResult(obj.optJSONObject("fileTransferResult")); true }
            else -> false
        }
    }

    // ── Roots / browse (v2 + capabilities) ────────────────────────────────────

    private fun handleRootsRequest() {
        val roots = facade.listRoots()
        val rootsArr = JSONArray()
        roots.forEach { rootsArr.put(rootJson(it)) }
        val payload =
            JSONObject().apply {
                put("roots", rootsArr)
                // Additive capability object — v2 peers ignore it (optJSONObject); v3 peers read it to
                // learn this device speaks the binary protocol. The envelope itself stays at the default
                // (v2) version because file_roots_response is answered to v2 peers too (plan §1.5), and a
                // v3 message must never be sent to a v2 peer.
                put("fileCapabilities", capabilitiesJson())
            }
        sender.send(envelope("file_roots_response", "fileRootsResponse", payload, v3 = false))
    }

    private fun capabilitiesJson(): JSONObject =
        JSONObject().apply {
            put("protocol", 3)
            put("binary", true)
            put("resume", true)
            put(
                "ops",
                JSONArray().apply {
                    put(FileManageOperations.DELETE)
                    put(FileManageOperations.RENAME)
                    put(FileManageOperations.COPY)
                    put(FileManageOperations.MOVE)
                    put(FileManageOperations.MKDIR)
                    put("search")
                    put("manifest")
                },
            )
            put("fullBrowse", rootsProvider.isFullBrowseGranted())
            put("push", true)
            // Whether a PC is ALLOWED to use the ops above (RemEx-fgmne): the person's switch, read fresh on
            // every roots request so a PC that reloads sees a change made a moment ago. Absent on a phone
            // that predates it, which the PC reads as "no".
            put("pcChanges", rootsProvider.isPcChangeAllowed())
            // Live preview and "Verify against…" (2026-10-08 redesign). Both read-only, both resolved through
            // facade.resolve, so they reach exactly what a browse reaches and nothing else.
            put("readRange", true)
            put("hash", true)
        }

    private fun handleBrowse(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath", "").trim('/')
        val node = facade.resolve(rootId, relativePath)
        if (node == null || !node.canRead) {
            sendBrowseError(requestId, rootId, relativePath, "Path not found or access denied.")
            return
        }
        val entries = JSONArray()
        node.listChildren().forEach { child ->
            entries.put(
                JSONObject().apply {
                    put("name", child.name)
                    put("isDirectory", child.isDirectory)
                    put("sizeBytes", child.length)
                    put("modifiedUnixMs", child.lastModifiedMs)
                }
            )
        }
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("rootId", rootId)
                put("relativePath", relativePath)
                put("entries", entries)
            }
        sender.send(envelope("file_browse_response", "fileBrowseResponse", payload, v3 = false))
    }

    private fun sendBrowseError(requestId: String, rootId: String, relativePath: String, error: String) {
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("rootId", rootId)
                put("relativePath", relativePath)
                put("entries", JSONArray())
                put("errorMessage", error)
            }
        sender.send(envelope("file_browse_response", "fileBrowseResponse", payload, v3 = false))
    }

    // ── Manage: delete / rename / copy / move / mkdir ─────────────────────────

    private fun handleManage(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath")
        val operation = req.optString("operation")
        val newName = req.optString("newName")
        val destinationPath = if (req.has("destinationPath")) req.optString("destinationPath") else null
        val overwrite = req.optBoolean("overwrite", false)

        // THE PERSON'S SWITCH, CHECKED ON EVERY REQUEST AND BEFORE ANYTHING IS RESOLVED (RemEx-fgmne).
        // The PC hides its buttons when this is off, but a screen can be stale and a request can be
        // forged, so this is the check that cannot be talked around: with the switch off, nothing here
        // touches a file, however writable the shared folder is. Every operation, including mkdir.
        if (!rootsProvider.isPcChangeAllowed()) {
            sendManage(requestId, false, PC_CHANGES_OFF_MESSAGE)
            return
        }

        // ONLY A FOLDER THE PERSON SHARED BY NAME, NEVER THE WHOLE-DEVICE VIEW. The facade resolves the
        // full-browse volume too (that is how it is browsed), and a delete there would reach Download,
        // DCIM and everything else device-wide. Nothing is resolved before this.
        if (rootsProvider.sharedRoots().none { it.rootId == rootId }) {
            sendManage(
                requestId,
                false,
                if (rootsProvider.fullBrowseVolumes().any { it.id == rootId }) FULL_BROWSE_READ_ONLY_MESSAGE
                else "File not found or access denied.",
            )
            return
        }

        // PATHS ARE NAMES TO WALK, NOT STRINGS TO TRUST: `..`, a backslash, a NUL, an empty segment or an
        // over-long name refuses the whole request here, before any resolver sees it. The resolver
        // checks again; this is the layer that does not depend on what a SAF provider does with a name.
        if (SharedPathPolicy.segments(relativePath) == null ||
            (destinationPath != null && SharedPathPolicy.segments(destinationPath) == null)
        ) {
            sendManage(requestId, false, "That path can't be used.")
            return
        }

        // The shared folder ITSELF is never "a file in it": delete, rename, copy and move of the root
        // would take the whole share (or its place in the Access list) with them.
        val namesRoot = relativePath.trim('/').isEmpty()
        if (namesRoot && operation != FileManageOperations.MKDIR) {
            sendManage(requestId, false, SHARED_FOLDER_ITSELF_MESSAGE)
            return
        }

        try {
            when (operation) {
                FileManageOperations.DELETE -> {
                    val node = facade.resolve(rootId, relativePath)
                    if (node == null || !node.canWrite) {
                        sendManage(requestId, false, "File not found or access denied.")
                    } else {
                        val ok = node.delete()
                        sendManage(requestId, ok, if (ok) null else "Delete failed.")
                    }
                }
                FileManageOperations.RENAME -> {
                    val node = facade.resolve(rootId, relativePath)
                    when {
                        node == null || !node.canWrite ->
                            sendManage(requestId, false, "File not found or access denied.")
                        newName.isBlank() -> sendManage(requestId, false, "A new name is required.")
                        // `.`, `..`, separators, NUL: a name, not a path (RemEx-xt0af).
                        !SharedPathPolicy.isSafeNewName(newName) ->
                            sendManage(requestId, false, "That name can't be used.")
                        node.renameTo(newName) -> sendManage(requestId, true, null)
                        else -> sendManage(requestId, false, "Rename failed.")
                    }
                }
                FileManageOperations.MKDIR -> {
                    val parent = facade.resolve(rootId, relativePath)
                    when {
                        parent == null || !parent.canWrite ->
                            sendManage(requestId, false, "Destination folder not found or read-only.")
                        newName.isBlank() -> sendManage(requestId, false, "A folder name is required.")
                        !SharedPathPolicy.isSafeNewName(newName) ->
                            sendManage(requestId, false, "That folder name can't be used.")
                        parent.findChild(newName) != null && !overwrite ->
                            sendManage(requestId, false, "A folder with that name already exists.")
                        parent.createDirectory(newName) != null -> sendManage(requestId, true, null)
                        else -> sendManage(requestId, false, "Could not create folder.")
                    }
                }
                FileManageOperations.COPY, FileManageOperations.MOVE -> {
                    // OFF THE CONTROL-MESSAGE COLLECTOR. A copy streams the whole file, and the collector
                    // is the one stream every later browse, roots and manage request waits behind, so an
                    // inline copy froze the PC's screen for as long as the file took and could not be
                    // stopped. It runs on the host's IO scope, in chunks that check for cancellation.
                    val isMove = operation == FileManageOperations.MOVE
                    scope.launch {
                        try {
                            copyOrMove(requestId, rootId, relativePath, destinationPath, overwrite, isMove)
                        } catch (e: CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            reportManageFailure(requestId, e)
                        }
                    }
                }
                else -> sendManage(requestId, false, "Unknown operation.")
            }
        } catch (e: Exception) {
            reportManageFailure(requestId, e)
        }
    }

    /**
     * Tells the PC a change did not happen WITHOUT telling it why in the provider's words. An exception
     * message from a SAF provider can carry an absolute path (`/storage/emulated/0/...`) or a content
     * URI, and the PC shows what the phone sends. The detail goes to the phone's own log only.
     */
    private fun reportManageFailure(requestId: String, e: Exception) {
        android.util.Log.w("FileHostHandler", "A change requested by the PC failed.", e)
        sendManage(requestId, false, MANAGE_FAILED_MESSAGE)
    }

    /**
     * Copy or move one FILE inside a shared folder. Runs on the host's IO scope (see [handleManage]).
     *
     * **NOTHING THAT EXISTS IS TOUCHED UNTIL THE NEW BYTES ARE SAFE (RemEx-fgmne review).** The first
     * version deleted the file being replaced before it copied anything, and never asked whether that
     * file WAS the source: pasting `a.txt` over itself with Replace deleted it, then copied from the
     * file it had just deleted. So:
     *  - a destination that is the source is refused outright;
     *  - a destination that is a folder is refused (a Replace would delete the folder's whole contents,
     *    and nobody asking for a file copy means that), and so is anything else of a different kind;
     *  - a replace copies to a temporary sibling first, and only once that has fully landed does the old
     *    file step aside, the copy take its name, and the old file go. If any step fails the old file is
     *    put back and the temporary copy removed;
     *  - the partial target is deleted in a `finally` on ANY failure or cancellation.
     */
    private suspend fun copyOrMove(
        requestId: String,
        rootId: String,
        relativePath: String,
        destinationPath: String?,
        overwrite: Boolean,
        isMove: Boolean,
    ) {
        if (destinationPath.isNullOrBlank()) {
            sendManage(requestId, false, "A destination path is required.")
            return
        }
        val source = facade.resolve(rootId, relativePath)
        if (source == null || !source.canRead) {
            sendManage(requestId, false, "Source not found or access denied.")
            return
        }
        if (source.isDirectory) {
            sendManage(requestId, false, "Copying folders is not supported.")
            return
        }
        val destDir = destinationPath.trim('/').substringBeforeLast('/', "")
        val destName = destinationPath.trim('/').substringAfterLast('/')
        if (destName.isBlank()) {
            sendManage(requestId, false, "A destination file name is required.")
            return
        }
        if (!SharedPathPolicy.isSafeNewName(destName)) {
            sendManage(requestId, false, "That destination file name can't be used.")
            return
        }
        val parent = facade.resolve(rootId, destDir)
        if (parent == null || !parent.canWrite) {
            sendManage(requestId, false, "Destination folder not found or read-only.")
            return
        }

        val existing = parent.findChild(destName)
        if (existing != null) {
            // THE SOURCE ITSELF, by path or by identity (a case-insensitive card finds `A.txt` for `a.txt`).
            val sameFile =
                SharedPathPolicy.segments(relativePath) == SharedPathPolicy.segments(destinationPath) ||
                    (existing.contentUri != null && existing.contentUri == source.contentUri)
            if (sameFile) {
                sendManage(requestId, false, "That is the same file. Pick a different folder or name.")
                return
            }
            if (existing.isDirectory) {
                sendManage(requestId, false, FOLDER_IN_THE_WAY_MESSAGE)
                return
            }
            if (!overwrite) {
                sendManage(requestId, false, "A file with that name already exists.")
                return
            }
        }

        val mime = source.mimeType ?: "application/octet-stream"
        // A replace lands in a temporary sibling first; a plain copy goes straight to its final name.
        val landingName = if (existing != null) ".remex-${safeStem(requestId)}.part" else destName
        val target = parent.createFile(mime, landingName)
        if (target == null) {
            sendManage(requestId, false, "Could not create the destination file.")
            return
        }

        var committed = false
        try {
            copyBytes(source, target)

            if (existing != null) {
                val backupName = ".remex-${safeStem(requestId)}.old"
                if (!existing.renameTo(backupName)) {
                    sendManage(requestId, false, "Could not replace the existing file, so nothing was changed.")
                    return
                }
                if (!target.renameTo(destName)) {
                    existing.renameTo(destName)
                    sendManage(requestId, false, "Could not replace the existing file, so nothing was changed.")
                    return
                }
                committed = true
                existing.delete()
            } else {
                committed = true
            }
        } finally {
            // Cancellation, an I/O error, a refused rename: whatever stopped it, no partial file stays.
            if (!committed) runCatching { target.delete() }
        }

        if (isMove && !source.delete()) {
            sendManage(requestId, false, "The file was copied, but the original could not be removed.")
            return
        }
        sendManage(requestId, true, null)
    }

    /** Streams [source] into [target] in chunks, checking for cancellation between each. */
    private suspend fun copyBytes(source: FileNode, target: FileNode) {
        val input = facade.openInput(source) ?: throw java.io.IOException("source unreadable")
        input.use { inp ->
            val output = facade.openOutput(target) ?: throw java.io.IOException("target unwritable")
            output.use { out ->
                val buffer = ByteArray(COPY_CHUNK_BYTES)
                while (true) {
                    currentCoroutineContext().ensureActive()
                    val read = inp.read(buffer)
                    if (read < 0) break
                    out.write(buffer, 0, read)
                }
            }
        }
    }

    private fun sendManage(requestId: String, success: Boolean, error: String?) {
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("success", success)
                if (error != null) put("errorMessage", error)
            }
        sender.send(envelope("file_manage_response", "fileManageResponse", payload, v3 = false))
    }

    // ── Root management (parity fix: previously unhandled → protocol hang) ─────

    private suspend fun handleRootManage(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val operation = req.optString("operation")
        var error: String? = null
        when (operation) {
            "remove" -> {
                val rootId = req.optString("rootId")
                if (rootId.isBlank() || !rootMutator.removeRoot(rootId)) {
                    error = "Could not remove that shared folder."
                }
            }
            "add" -> {
                // Adding a shared root on Android requires an on-device SAF folder pick; it cannot be
                // performed remotely. Respond with the current roots and an explanatory message rather
                // than leaving the request unanswered (the parity gap this fixes).
                error = "Adding a shared folder must be done on the phone."
            }
            else -> error = "Unknown root operation."
        }
        val roots = JSONArray()
        facade.listRoots().forEach { roots.put(rootJson(it)) }
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("roots", roots)
                if (error != null) put("errorMessage", error)
            }
        sender.send(envelope("file_root_manage_response", "fileRootManageResponse", payload, v3 = false))
    }

    // ── Volumes / search / metadata / thumbnail ───────────────────────────────

    private fun handleVolumes(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val granted = rootsProvider.isFullBrowseGranted()
        val volumes = JSONArray()
        if (granted) {
            facade.listVolumes().forEach { v ->
                volumes.put(
                    JSONObject().apply {
                        put("id", v.id)
                        put("label", v.label)
                        put("path", v.path)
                        put("totalBytes", v.totalBytes)
                        put("freeBytes", v.freeBytes)
                        put("kind", v.kind)
                    }
                )
            }
        }
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("volumes", volumes)
                put("fullBrowseGranted", granted)
            }
        sender.send(envelope("file_volumes_response", "fileVolumesResponse", payload, v3 = true))
    }

    private fun handleSearch(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = if (req.has("relativePath")) req.optString("relativePath").trim('/') else ""
        val query = req.optString("query").lowercase()
        val requestedCap = req.optInt("maxResults", FileTransferLimits.SEARCH_MAX_RESULTS)
        val cap = requestedCap.coerceIn(1, FileTransferLimits.SEARCH_MAX_RESULTS)

        val entries = JSONArray()
        var truncated = false
        val start = facade.resolve(rootId, relativePath)
        if (start == null || !start.canRead || query.isBlank()) {
            sendSearch(requestId, entries, false, if (query.isBlank()) "A search term is required." else "Path not found.")
            return
        }
        // Iterative BFS so a deep tree cannot blow the stack; stop as soon as the cap is exceeded.
        val queue = ArrayDeque<Pair<FileNode, String>>()
        queue.add(start to relativePath)
        var visited = 0
        while (queue.isNotEmpty()) {
            val (node, prefix) = queue.removeFirst()
            if (++visited > 20_000) { truncated = true; break } // hard traversal ceiling
            val children =
                try {
                    node.listChildren()
                } catch (e: Exception) {
                    continue
                }
            for (child in children) {
                val childRel = if (prefix.isEmpty()) child.name else "$prefix/${child.name}"
                if (child.name.lowercase().contains(query)) {
                    if (entries.length() >= cap) {
                        truncated = true
                        break
                    }
                    entries.put(
                        JSONObject().apply {
                            put("name", child.name)
                            put("relativePath", childRel)
                            put("isDirectory", child.isDirectory)
                            put("sizeBytes", child.length)
                            put("modifiedUnixMs", child.lastModifiedMs)
                        }
                    )
                }
                if (child.isDirectory) queue.add(child to childRel)
            }
            if (truncated) break
        }
        sendSearch(requestId, entries, truncated, null)
    }

    private fun sendSearch(requestId: String, entries: JSONArray, truncated: Boolean, error: String?) {
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("entries", entries)
                put("truncated", truncated)
                if (error != null) put("errorMessage", error)
            }
        sender.send(envelope("file_search_response", "fileSearchResponse", payload, v3 = true))
    }

    /**
     * Answers `file_manifest_request` (RemEx-q3twg): one page of a recursive subtree listing, so a peer
     * can fan a folder out into the ordinary per-file transfers it already performs.
     *
     * The manifest is a LISTING and moves no bytes — every file it names still faces the normal
     * transfer authorization when it is actually asked for.
     *
     * Mirrors the PC host's walk exactly, and the two halves must stay in step: pre-order, children in
     * ordinal name order, directories emitted in their own right (so an empty folder survives the trip),
     * and a cursor of `{emittedSoFar}|{lastRelativePath}` that carries all the resume state there is. The
     * cursor is opaque to clients by contract, which is what lets this side hold no per-request state —
     * a page survives a reconnect, and an abandoned enumeration costs nothing to forget.
     */
    private fun handleManifest(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = if (req.has("relativePath")) req.optString("relativePath").trim('/') else ""
        val requestedPageSize = req.optInt("maxEntries", FileTransferLimits.MANIFEST_DEFAULT_ENTRIES_PER_PAGE)
        val pageSize =
            if (requestedPageSize <= 0) FileTransferLimits.MANIFEST_DEFAULT_ENTRIES_PER_PAGE
            else minOf(requestedPageSize, FileTransferLimits.MANIFEST_MAX_ENTRIES_PER_PAGE)

        val base = facade.resolve(rootId, relativePath)
        if (base == null || !base.canRead || !base.isDirectory) {
            sendManifest(requestId, rootId, relativePath, JSONArray(), null, null, false, "Folder not found.")
            return
        }

        val (cursorEmitted, cursorPath) = parseManifestCursor(req.optString("cursor"))
        val cursorSegments = toBaseRelativeCursorSegments(cursorPath, relativePath)
        // A cursor this walk did not produce restarts from page one, so its count must restart too.
        val emittedBefore = if (cursorSegments == null) 0L else cursorEmitted

        val state = ManifestPageState(pageSize = pageSize, emittedBefore = emittedBefore)
        manifestWalk(base, relativePath, cursorSegments, 0, state)

        val totals =
            if (cursorSegments == null) countSubtree(base) else null

        val nextCursor =
            if (state.truncated || state.lastPath == null || state.entries.length() < pageSize) null
            else "${emittedBefore + state.entries.length()}|${state.lastPath}"

        sendManifest(requestId, rootId, relativePath, state.entries, nextCursor, totals, state.truncated, null)
    }

    /** Running state of one manifest page. See [handleManifest]. */
    private class ManifestPageState(val pageSize: Int, val emittedBefore: Long) {
        val entries = JSONArray()
        var lastPath: String? = null
        var truncated = false
        val full: Boolean get() = truncated || entries.length() >= pageSize
    }

    /** Whole-subtree totals for the first page. [complete] is false when the budget cut the count short. */
    private class ManifestTotals(val files: Long, val directories: Long, val bytes: Long, val complete: Boolean)

    /**
     * Emits one directory's children in ordinal name order, recursing depth-first. While
     * [cursorSegments] is non-null the walk is POSITIONING rather than emitting: names ordering before
     * the cursor segment at this [depth] are skipped, the name equal to it is descended into (it was
     * emitted on an earlier page), and everything after it resumes ordinary emission.
     */
    private fun manifestWalk(
        dir: FileNode,
        dirRelative: String,
        cursorSegments: List<String>?,
        depth: Int,
        state: ManifestPageState,
    ) {
        if (state.full) return

        val children =
            try {
                dir.listChildren().sortedWith(compareBy { it.name })
            } catch (e: Exception) {
                // An unreadable subtree is skipped, not fatal — the same choice handleSearch makes.
                // Failing the whole folder because one directory said no is the worse answer.
                return
            }

        var positioning = cursorSegments != null && depth < cursorSegments.size
        var segments = cursorSegments

        for (child in children) {
            if (state.full) return

            val childRelative = if (dirRelative.isEmpty()) child.name else "$dirRelative/${child.name}"

            if (positioning) {
                val comparison = child.name.compareTo(segments!![depth])
                if (comparison < 0) continue
                if (comparison == 0) {
                    val isCursorLeaf = depth == segments.size - 1
                    if (child.isDirectory) {
                        manifestWalk(
                            child,
                            childRelative,
                            if (isCursorLeaf) null else segments,
                            if (isCursorLeaf) 0 else depth + 1,
                            state,
                        )
                    }
                    // The cursor entry itself was emitted on the previous page; never emit it twice.
                    continue
                }
                // Past the cursor at this level: this sibling and everything after it is new.
                positioning = false
                segments = null
            }

            if (state.emittedBefore + state.entries.length() >= FileTransferLimits.MANIFEST_MAX_TOTAL_ENTRIES) {
                state.truncated = true
                return
            }

            state.entries.put(
                JSONObject().apply {
                    put("relativePath", childRelative)
                    put("isDirectory", child.isDirectory)
                    put("sizeBytes", if (child.isDirectory) 0L else child.length)
                    put("modifiedUnixMs", child.lastModifiedMs)
                }
            )
            state.lastPath = childRelative

            if (child.isDirectory) manifestWalk(child, childRelative, null, 0, state)
        }
    }

    /**
     * Counts the whole subtree for the first page's totals, giving up at
     * [FileTransferLimits.MANIFEST_COUNT_BUDGET_ENTRIES] and reporting the numbers as lower bounds.
     * Iterative, so a pathological depth cannot blow the stack.
     */
    private fun countSubtree(base: FileNode): ManifestTotals {
        var files = 0L
        var directories = 0L
        var bytes = 0L
        var visited = 0L
        val pending = ArrayDeque<FileNode>()
        pending.add(base)

        while (pending.isNotEmpty()) {
            val dir = pending.removeFirst()
            val children =
                try {
                    dir.listChildren()
                } catch (e: Exception) {
                    continue
                }

            for (child in children) {
                if (++visited > FileTransferLimits.MANIFEST_COUNT_BUDGET_ENTRIES) {
                    return ManifestTotals(files, directories, bytes, complete = false)
                }
                if (child.isDirectory) {
                    directories++
                    pending.add(child)
                } else {
                    files++
                    bytes += child.length
                }
            }
        }

        return ManifestTotals(files, directories, bytes, complete = true)
    }

    /**
     * Cursor format: `{entriesEmittedSoFar}|{lastRelativePath}`. A malformed cursor restarts from the
     * beginning rather than failing: it is client-supplied text, and the position it names grants
     * nothing the request did not already have.
     */
    private fun parseManifestCursor(cursor: String?): Pair<Long, String?> {
        if (cursor.isNullOrBlank()) return 0L to null
        val separator = cursor.indexOf('|')
        if (separator <= 0) return 0L to null
        val emitted = cursor.substring(0, separator).toLongOrNull()?.takeIf { it >= 0 } ?: return 0L to null
        val path = cursor.substring(separator + 1)
        return if (path.isEmpty()) 0L to null else emitted to path
    }

    /**
     * Turns a cursor's ROOT-relative `lastPath` into segments relative to the requested folder
     * ([baseRelative]), matching the PC host's `ToBaseRelativeCursorSegments` (docs/API_CONTRACTS.md,
     * "Folder Manifest Paging"). Entry paths carry the base prefix, so the walk, which compares
     * segments against the base's own children, needs it stripped first; without that every page after
     * the first repeats or skips entries for any folder other than the root. A path that is not under
     * the base, or that names the base itself, is not a cursor this walk produced: null restarts it.
     */
    private fun toBaseRelativeCursorSegments(cursorPath: String?, baseRelative: String): List<String>? {
        if (cursorPath.isNullOrEmpty()) return null
        val withinBase =
            if (baseRelative.isEmpty()) {
                cursorPath
            } else {
                val prefix = "$baseRelative/"
                if (!cursorPath.startsWith(prefix)) return null
                cursorPath.substring(prefix.length)
            }
        return withinBase.split('/').filter { it.isNotEmpty() }.takeIf { it.isNotEmpty() }
    }

    private fun sendManifest(
        requestId: String,
        rootId: String,
        relativePath: String,
        entries: JSONArray,
        nextCursor: String?,
        totals: ManifestTotals?,
        truncated: Boolean,
        error: String?,
    ) {
        val payload =
            JSONObject().apply {
                put("requestId", requestId)
                put("rootId", rootId)
                put("relativePath", relativePath)
                put("entries", entries)
                if (nextCursor != null) put("nextCursor", nextCursor)
                if (totals != null) {
                    put("totalFiles", totals.files)
                    put("totalDirectories", totals.directories)
                    put("totalBytes", totals.bytes)
                    put("totalsComplete", totals.complete)
                }
                put("truncated", truncated)
                if (error != null) put("errorMessage", error)
            }
        sender.send(envelope("file_manifest_response", "fileManifestResponse", payload, v3 = true))
    }

    private fun handleMetadata(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath")
        val node = facade.resolve(rootId, relativePath)
        val payload = JSONObject().apply { put("requestId", requestId) }
        if (node == null || !node.canRead) {
            payload.put("size", 0)
            payload.put("createdUtc", 0)
            payload.put("modifiedUtc", 0)
            payload.put("isDirectory", false)
            payload.put("readOnly", true)
            payload.put("errorMessage", "Not found or access denied.")
        } else {
            payload.put("size", node.length)
            // SAF exposes only last-modified; use it for both created and modified.
            payload.put("createdUtc", node.lastModifiedMs)
            payload.put("modifiedUtc", node.lastModifiedMs)
            payload.put("isDirectory", node.isDirectory)
            if (node.isDirectory) {
                payload.put("itemCount", runCatching { node.listChildren().size }.getOrDefault(0))
            }
            node.mimeType?.let { payload.put("mimeType", it) }
            payload.put("readOnly", !node.canWrite)
        }
        sender.send(envelope("file_metadata_response", "fileMetadataResponse", payload, v3 = true))
    }

    private fun handleThumbnail(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath")
        val maxDim = req.optInt("maxDim", FileTransferLimits.THUMBNAIL_DEFAULT_MAX_DIM)
        val payload = JSONObject().apply { put("requestId", requestId) }
        val node = facade.resolve(rootId, relativePath)
        if (node == null || !node.canRead || node.isDirectory) {
            payload.put("errorMessage", "Not found or not an image/video.")
        } else {
            val jpeg =
                try {
                    facade.loadThumbnailJpeg(node, maxDim, FileTransferLimits.THUMBNAIL_MAX_BYTES)
                } catch (e: Exception) {
                    null
                }
            if (jpeg != null) {
                payload.put("jpegBase64", Base64.encodeToString(jpeg, Base64.NO_WRAP))
            } else {
                payload.put("errorMessage", "No thumbnail available.")
            }
        }
        sender.send(envelope("file_thumbnail_response", "fileThumbnailResponse", payload, v3 = true))
    }

    /**
     * Up to 1 MiB of one file, for the PC's live preview (2026-10-08 redesign). Read-only: it resolves through
     * [FileSystemFacade.resolve], so the shared-folder check runs on every request exactly as a browse's does,
     * and the "Let your PC change files" switch is not needed. Off the control-message collector, like a copy,
     * so a slow provider never holds up the browse behind it.
     */
    private val readPermits = Semaphore(READ_CONCURRENCY)
    private val hashPermits = Semaphore(HASH_CONCURRENCY)

    private fun handleReadRange(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath")
        val offset = req.optLong("offset", 0L)
        val length = req.optInt("length", 0)
        val fromEnd = req.optBoolean("fromEnd", false)
        scope.launch {
            val payload = JSONObject().apply { put("requestId", requestId) }
            try {
                readPermits.withPermit { readRangeInto(payload, rootId, relativePath, offset, length, fromEnd) }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                android.util.Log.w("FileHostHandler", "A range read requested by the PC failed.", e)
                payload.remove("dataBase64")
                payload.put("errorMessage", READ_FAILED_MESSAGE)
            }
            sender.send(envelope("file_read_range_response", "fileReadRangeResponse", payload, v3 = true))
        }
    }

    private suspend fun readRangeInto(
        payload: JSONObject, rootId: String, relativePath: String, offset: Long, length: Int, fromEnd: Boolean,
    ) {
        if (offset < 0 || length < 1 || length > FileTransferLimits.READ_RANGE_MAX_BYTES) {
            payload.put("errorMessage", "A read must be between 1 and ${FileTransferLimits.READ_RANGE_MAX_BYTES} bytes.")
            return
        }
        val node = facade.resolve(rootId, relativePath)
        if (node == null || !node.canRead || node.isDirectory) {
            payload.put("errorMessage", READ_NOT_A_FILE_MESSAGE)
            return
        }
        val job = currentCoroutineContext()[Job]
        val checkCancelled = { job?.ensureActive() ?: Unit }
        val size = node.length
        // A SIZE OF 0 MEANS "UNKNOWN" AS OFTEN AS "EMPTY": DocumentFile.length() is 0 whenever a provider omits
        // COLUMN_SIZE (RemEx-xrb2v). Trusting it would answer eof on every read and serve the top of a log as its tail.
        val sizeKnown = size > 0
        if (fromEnd && !sizeKnown) {
            val tail = tailOfUnknownSize(node, length, checkCancelled)
            if (tail == null) {
                payload.put("errorMessage", READ_FAILED_MESSAGE)
            } else {
                putRead(payload, tail.first, tail.second, fileSize = tail.third, eof = true, node.lastModifiedMs)
            }
            return
        }
        val start = if (fromEnd) maxOf(0L, size - length) else offset
        val data =
            if (sizeKnown && start >= size) ByteArray(0)
            else facade.readRange(node, start, length, checkCancelled)
        if (data == null) {
            payload.put("errorMessage", READ_FAILED_MESSAGE)
            return
        }
        val reachedEnd = data.size < length || (sizeKnown && start + data.size >= size)
        // With the size unknown, what was read is a lower bound on it, and exact once the end was reached.
        val fileSize = if (sizeKnown) maxOf(size, start + data.size) else start + data.size
        putRead(payload, start, data, fileSize, reachedEnd, node.lastModifiedMs)
    }

    private fun putRead(payload: JSONObject, start: Long, data: ByteArray, fileSize: Long, eof: Boolean, modifiedMs: Long) {
        payload.put("offset", start)
        payload.put("dataBase64", JavaBase64.getEncoder().encodeToString(data))
        payload.put("fileSize", fileSize)
        payload.put("modifiedUtc", modifiedMs)
        payload.put("eof", eof)
    }

    /**
     * The last [length] bytes of a file whose provider will not say how big it is: streamed to the end through a
     * ring buffer, checking for cancellation between pieces. Returns (start offset, bytes, total size), or null
     * when the file cannot be opened.
     */
    private fun tailOfUnknownSize(node: FileNode, length: Int, checkCancelled: () -> Unit): Triple<Long, ByteArray, Long>? =
        facade.openInput(node)?.use { input ->
            val ring = ByteArray(length)
            val piece = ByteArray(64 * 1024)
            var total = 0L
            while (true) {
                checkCancelled()
                val n = input.read(piece)
                if (n < 0) break
                for (i in 0 until n) ring[((total + i) % length).toInt()] = piece[i]
                total += n
            }
            val kept = minOf(total, length.toLong()).toInt()
            val out = ByteArray(kept)
            val first = total - kept
            for (i in 0 until kept) out[i] = ring[((first + i) % length).toInt()]
            Triple(first, out, total)
        }

    /**
     * SHA-256 of one file, for "Compute SHA-256" and "Verify against…" on the PC (2026-10-08 redesign). The same
     * read-only gate as [handleReadRange]. Streams through [MessageDigest] in 64 KiB pieces and checks for
     * cancellation between them, so hashing a long video never blocks the collector and stops with the host.
     */
    private fun handleHash(req: JSONObject?) {
        req ?: return
        val requestId = req.optString("requestId")
        val rootId = req.optString("rootId")
        val relativePath = req.optString("relativePath")
        scope.launch {
            val payload = JSONObject().apply { put("requestId", requestId) }
            try {
                hashPermits.withPermit { hashInto(payload, rootId, relativePath) }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                android.util.Log.w("FileHostHandler", "A hash requested by the PC failed.", e)
                payload.remove("sha256")
                payload.put("errorMessage", READ_FAILED_MESSAGE)
            }
            sender.send(envelope("file_hash_response", "fileHashResponse", payload, v3 = true))
        }
    }

    private suspend fun hashInto(payload: JSONObject, rootId: String, relativePath: String) {
        val node = facade.resolve(rootId, relativePath)
        if (node == null || !node.canRead || node.isDirectory) {
            payload.put("errorMessage", READ_NOT_A_FILE_MESSAGE)
        } else {
            val digest = MessageDigest.getInstance("SHA-256")
            val opened =
                facade.openInput(node)?.use { input ->
                    val buffer = ByteArray(64 * 1024)
                    while (true) {
                        currentCoroutineContext().ensureActive()
                        val n = input.read(buffer)
                        if (n < 0) break
                        digest.update(buffer, 0, n)
                    }
                    true
                } ?: false
            if (opened) {
                payload.put("sha256", JavaBase64.getEncoder().encodeToString(digest.digest()))
            } else {
                payload.put("errorMessage", READ_FAILED_MESSAGE)
            }
        }
    }

    // ── v3 binary transfer (Android served: PC downloads-from / uploads-to Android) ──

    private fun handleOffer(req: JSONObject?) {
        req ?: return
        val transferId = req.optString("transferId")
        val mode = req.optString("mode")
        val destRoot = if (req.has("destRoot")) req.optString("destRoot") else null
        val destRelativePath = if (req.has("destRelativePath")) req.optString("destRelativePath") else null
        val fileName = req.optString("fileName")
        // Defaulted to 0, NOT to the -1 that mintPushGrants uses, and the difference is load-bearing:
        // an offer that omits the size must not accidentally match a grant minted from an offer that
        // also omitted it. Harmonising these two defaults would silently reopen that hole with every
        // test still green. (RemEx-ccqb.)
        val size = req.optLong("size", 0L)
        val resumeRequested = req.optBoolean("resumeRequested", false)

        if (transferId.isBlank()) return

        // `size` is a bare long on the wire — remex.core declares it `required long Size` with no
        // validator — so a peer can state a negative one. Nothing downstream is written to expect
        // that: it would disable the byte ceiling in HostReceiveSession and let the completion check
        // wave the transfer through, which is the same unbounded-write hole a zero size used to open.
        // Refused for every mode, because an upload has no business declaring one either.
        if (size < 0) {
            sendReady(transferId, false, 0, "A transfer cannot declare a negative size.")
            return
        }

        // **ACCEPTING AN OFFER WE CANNOT CARRY IS WORSE THAN REFUSING IT (RemEx-iq484).** Every mode
        // below moves its bytes over the binary channel, and the Android wiring opens that channel
        // lazily, in response to this very offer - AndroidFileTransferHost awaits ensureBinaryChannel
        // immediately before handing the message here. That await can fail three silent ways: a blank
        // host, no pinned SPKI for it, or a dial the host refused. Its result was discarded, so a
        // failure arrived here as an ordinary offer and was answered accepted=true.
        //
        // What the PC did with that: believed the phone was ready, found no channel, logged "the peer
        // acknowledged but its binary channel is not connected" and sent NOTHING back. No cancel, no
        // result. The transfer was abandoned mid-negotiation, this device kept a receive session and a
        // staging .remexpart that only the 7-day orphan sweep would collect, and the person watching
        // saw a transfer they had accepted simply never arrive.
        //
        // Declining is symmetric with what the PC already does in the mirror-image case: when IT has
        // no channel on the download path it answers accepted=false with a reason rather than going
        // quiet (TransferSessionManager.cs:1184-1188). The reason names THIS device deliberately - the
        // PC's own message says only that the channel is not connected, which reads as the PC's fault.
        if (!channel.isOpen) {
            sendReady(transferId, false, 0, "This device could not open its binary file channel.")

            // REPORTED ONLY WHEN A GRANT EXISTS, WHICH IS THE SAME RULE EVERY OTHER PUSH REFUSAL
            // FOLLOWS. A user who answered a prompt is owed an explanation for the silence that
            // came after it; a download or upload raised no prompt and has a caller to report to.
            // The grant check is also what stops a paired PC from using a dead channel to raise
            // notifications for pushes nobody agreed to - hasGrant, not isGrantedFor, because a
            // grant for the wrong file still means this user answered something under this id.
            if (pushConsent.hasGrant(transferId)) reportRefusal(PushRefusal.ChannelUnavailable)
            return
        }

        when (mode) {
            FileTransferModes.DOWNLOAD -> beginHostSend(transferId, destRoot, destRelativePath, fileName)
            FileTransferModes.UPLOAD ->
                beginHostReceive(transferId, destRoot, destRelativePath, fileName, size, resumeRequested)

            FileTransferModes.PUSH -> {
                // A push is only allowed under an id this device minted after the user accepted a
                // file_push_offer. Without this the consent prompt was merely conventional: a paired
                // PC could invent an id, skip the offer, and land files in any writable shared root
                // with no prompt shown (RemEx-z6lh).
                //
                // Checked HERE rather than in beginHostReceive because UPLOAD shares that function
                // and must not be gated - an upload targets a folder the user already shared for
                // writing, so the share is the consent.
                // Checked against the FILE NAME AND SIZE, not the id alone. An id proves some prompt
                // was answered; only the name and size prove it was answered about this file. Without
                // the name, an id minted for one file could be negotiated carrying another
                // (RemEx-tutz); without the size, the same name could arrive five gigabytes larger
                // than the figure the prompt showed (RemEx-ccqb). Both were accepted with no second
                // prompt.
                //
                // No release on this path, unlike the declines inside beginHostReceive: the id may be
                // perfectly valid and merely mis-addressed, and throwing away a grant on the strength
                // of a message that failed its own check would let a bad offer cancel a good one.
                if (!pushConsent.isGrantedFor(transferId, fileName, size)) {
                    sendReady(transferId, false, 0, "This push was not accepted on the device.")

                    // A MISMATCH IS NOT THE FORGED CASE, and an earlier version of this reported
                    // neither. isGrantedFor fails two ways: no grant for the id at all (nobody here
                    // agreed to anything — stay silent), or a grant that names a different file. The
                    // second means this device DID accept something under that id and the PC then
                    // negotiated another file, which to the user is simply the file they approved
                    // never arriving. hasGrant is what tells the two apart.
                    if (pushConsent.hasGrant(transferId)) reportRefusal(PushRefusal.OfferedFileDiffers)
                    return
                }

                // **THE PHONE PICKS WHERE A PUSHED FILE LANDS, NOT THE PC (RemEx-h1p5).** The PC sends
                // no destRoot at all — it has no way to know what this device has shared, and no
                // business choosing a folder on somebody else's phone. beginHostReceive requires one
                // and refused every push outright, so the consent-gated push has never delivered a
                // byte: the user tapped Allow, the PC got its transfer ids, and each file was then
                // declined with "A destination shared root is required."
                //
                // Resolving it from this device's own shared folders is the same reasoning the UPLOAD
                // branch above already relies on — a folder shared for writing IS the consent to write
                // there — with the push prompt on top of it, not instead of it.
                val pushRoot = pushDestinationRoot(facade.listRoots())
                if (pushRoot == null) {
                    // Release the id: this transfer is over, and a grant left behind would sit in the
                    // registry authorising a push that can never arrive.
                    pushConsent.release(transferId)
                    // The most actionable refusal there is: a file was accepted and there is nowhere
                    // to put it.
                    reportRefusal(PushRefusal.NoWritableSharedFolder)
                    sendReady(
                        transferId,
                        false,
                        0,
                        "No folder on this device is shared for writing, so there is nowhere to save " +
                            "the file. Share a folder in RemEx first.",
                    )
                    return
                }

                // Null relative path: pushed files go to the top of the chosen folder. The PC named no
                // subfolder and inventing one would put the file somewhere the user did not expect.
                // It is also what keeps the fileName guard below sufficient — with no relative path
                // there is no path assembly for a crafted name to escape through.
                beginHostReceive(
                    transferId,
                    pushRoot,
                    null,
                    fileName,
                    size,
                    resumeRequested,
                    replaceExisting = false,
                )
            }
            else -> sendReady(transferId, false, 0, "Unsupported transfer mode.")
        }
    }

    /** PC uploads/pushes to Android: Android receives, staging + resume, then commits to SAF on complete. */
    private fun beginHostReceive(
        transferId: String,
        destRoot: String?,
        destRelativePath: String?,
        fileName: String,
        size: Long,
        resumeRequested: Boolean,
        /** True for UPLOAD (replace on name collision), false for PUSH (let SAF uniquify). */
        replaceExisting: Boolean = true,
    ) {
        // Every decline below hands a PUSH grant back, and the reason is narrower than it was when
        // this was written. A grant is now bound to the file name it was minted for (RemEx-tutz), so
        // a leftover one can only ever re-deliver the very file the user approved — it is no longer a
        // blank cheque a hostile PC could spend on something else. What is left is simply that these
        // declines end the transfer: the destination is unusable or the name is unfilable, and a grant
        // for a transfer that can never happen is the wrong thing to keep sitting in the registry.
        //
        // Contrast the name-mismatch check in the PUSH branch, which deliberately does NOT release:
        // a decline here is evidence about the TRANSFER, while a mismatch is evidence about one
        // MESSAGE, and the grant behind it may be perfectly good. (RemEx-h1p5, RemEx-tutz.)
        //
        // The refusal is also reported to whoever can show it (RemEx-gipu), but ONLY for a push: the
        // user answered a prompt and is owed an explanation for the silence that followed. An upload
        // is the PC's own operation and the PC already sees the decline reason.
        fun decline(reason: String, refusal: PushRefusal) {
            if (!replaceExisting) {
                pushConsent.release(transferId)
                reportRefusal(refusal)
            }
            sendReady(transferId, false, 0, reason)
        }

        if (destRoot.isNullOrBlank()) {
            decline("A destination shared root is required.", PushRefusal.NoWritableSharedFolder)
            return
        }
        // A NAME, NOT A PATH: blank, `.`, `..`, a separator, NUL or an over-long name is refused
        // (RemEx-xt0af). The PC can now drive uploads, so this is no longer only a push's rule.
        if (!SharedPathPolicy.isSafeName(fileName)) {
            decline("Invalid file name.", PushRefusal.UnusableFileName)
            return
        }
        // An upload replaces, so it gets handleManage's rule: only a folder shared by name, never the
        // whole-device view the facade also resolves (RemEx-ctcxv.20).
        if (replaceExisting && rootsProvider.sharedRoots().none { it.rootId == destRoot }) {
            decline(
                if (rootsProvider.fullBrowseVolumes().any { it.id == destRoot }) FULL_BROWSE_READ_ONLY_MESSAGE
                else "File not found or access denied.",
                PushRefusal.DestinationUnavailable,
            )
            return
        }
        val parent = facade.resolve(destRoot, (destRelativePath ?: "").trim('/'))
        if (parent == null || !parent.canWrite) {
            decline("Destination folder not found or read-only.", PushRefusal.DestinationUnavailable)
            return
        }
        if (replaceExisting && parent.findChild(fileName)?.isDirectory == true) {
            decline(FOLDER_IN_THE_WAY_MESSAGE, PushRefusal.DestinationUnavailable)
            return
        }

        stagingDir.mkdirs()
        val partial = File(stagingDir, safeStem(transferId) + ".remexpart")
        val manifest = File(stagingDir, safeStem(transferId) + ".manifest.json")

        var startOffset = 0L
        val digest = MessageDigest.getInstance("SHA-256")
        if (resumeRequested && partial.exists() && manifestMatches(manifest, transferId, size, fileName, destRoot)) {
            val len = partial.length()
            if (len in 0..size) {
                // Re-hash the surviving partial (incremental hash state can't be serialized — plan §1.3).
                partial.inputStream().use { input ->
                    val buf = ByteArray(65536)
                    while (true) {
                        val r = input.read(buf)
                        if (r <= 0) break
                        digest.update(buf, 0, r)
                    }
                }
                startOffset = len
            } else {
                partial.delete()
            }
        } else {
            partial.delete()
            writeManifest(manifest, transferId, size, fileName, destRoot, destRelativePath)
        }
        if (startOffset == 0L) writeManifest(manifest, transferId, size, fileName, destRoot, destRelativePath)

        val session =
            HostReceiveSession(
                transferId = transferId,
                destRoot = destRoot,
                destRelativePath = destRelativePath,
                fileName = fileName,
                expectedSize = size,
                partial = partial,
                manifest = manifest,
                digest = digest,
                bytesReceived = startOffset,
                lastAcked = startOffset,
                replaceExisting = replaceExisting,
            )
        receiveSessions[transferId]?.close()
        receiveSessions[transferId] = session
        channel.registerSink(transferId, session)
        sendReady(transferId, true, startOffset, null)
    }

    /** PC downloads from Android: Android streams data frames out with ack-driven backpressure. */
    private fun beginHostSend(
        transferId: String,
        srcRoot: String?,
        srcRelativePath: String?,
        fileName: String,
    ) {
        if (srcRoot.isNullOrBlank() || fileName.isBlank()) {
            sendReady(transferId, false, 0, "A source file is required.")
            return
        }
        val rel = combineRelative(srcRelativePath, fileName)
        val node = facade.resolve(srcRoot, rel)
        if (node == null || !node.canRead || node.isDirectory) {
            sendReady(transferId, false, 0, "Source file not found or access denied.")
            return
        }
        val size = node.length
        sendReady(transferId, true, 0, null)

        val session = HostSendSession(transferId)
        sendSessions[transferId] = session

        // STARTED LAZILY SO session.job IS SET BEFORE THE BODY CAN RUN (review of RemEx-xrb2v).
        // `session.job = scope.launch { … }` only writes the field when launch RETURNS, and on any
        // dispatcher but Unconfined the body can already be suspended in the drain by then. Both of
        // this send's abort paths are `job?.cancel()` — onChannelClosed and the inbound ERROR frame —
        // so a null job in that window makes them silent no-ops and the drain, which has no deadline
        // by design, waits until the socket itself drops. The drain's whole safety argument rests on
        // those two cancels actually landing.
        session.job =
            scope.launch(start = CoroutineStart.LAZY) {
                val digest = MessageDigest.getInstance("SHA-256")
                var sent = 0L
                try {
                    val input = facade.openInput(node) ?: throw IllegalStateException("Cannot open source.")
                    input.use {
                        // TWO BUFFERS AND A ONE-CHUNK LOOKAHEAD, so `final` is derived from EOF rather
                        // than from `size` (review of RemEx-xrb2v). `size` is node.length, read BEFORE
                        // the file was opened, and it is not reliable: FileSystemFacade returns
                        // DocumentFile.length(), which is 0 whenever a SAF provider omits COLUMN_SIZE.
                        // The old `sent + read >= size` then marked the FIRST frame final on a
                        // multi-megabyte file, and on a file that had shrunk since it was measured it
                        // marked NO frame final at all. Reading one chunk ahead removes the dependence.
                        //
                        // Swapped rather than copied: this runs once per 64 KB of every transfer, and
                        // copying each chunk into a right-sized array would add an allocation per frame.
                        var cur = ByteArray(FileTransferLimits.DATA_PAYLOAD_BYTES)
                        var next = ByteArray(FileTransferLimits.DATA_PAYLOAD_BYTES)
                        var curLen = it.read(cur)
                        while (curLen > 0) {
                            val nextLen = it.read(next)
                            val isFinal = nextLen <= 0
                            // Backpressure: never exceed the unacked cap.
                            awaitAck(session.ackSignal) { sent - session.committedOffset <= maxUnackedBytes }
                            if (!channel.sendData(transferId, sent, cur, curLen, isFinal)) {
                                throw IllegalStateException("Binary channel closed.")
                            }
                            digest.update(cur, 0, curLen)
                            sent += curLen

                            val swap = cur
                            cur = next
                            next = swap
                            curLen = nextLen
                        }
                    }

                    // WHAT WE PROMISED AND WHAT WE SENT MUST MATCH, and a mismatch is loud rather than
                    // silent (review). The PC negotiated this transfer against `size`; sending a
                    // different number of bytes leaves it verifying a file it was told the wrong length
                    // for. Both directions were previously silent: a file that shrank produced a
                    // permanent hang below, and a provider reporting 0 made the drain a no-op and left
                    // this bead's bug fully live behind a guard doc claiming it was fixed.
                    // GATED ON size > 0, BECAUSE ZERO MEANS "UNKNOWN" ON THIS WIRE, NOT "EMPTY".
                    // The PC receiver says so explicitly and treats it as a product decision:
                    // TransferSessionManager.cs:60 — "a declared size of ZERO is legitimate — a phone
                    // reports it for a content URI whose length it cannot read" — and it gates both
                    // its overshoot bound (:345) and its completion check (:385) on ExpectedSize > 0.
                    // An unconditional throw here would have failed every download from a SAF provider
                    // that omits COLUMN_SIZE: a path that works today, where the ONLY defect was the
                    // missing drain this bead exists to add. Bounding the drain on `sent` already makes
                    // the unknown-size case correct without needing a declared length at all.
                    if (size > 0 && sent != size) {
                        throw IllegalStateException(
                            "Source changed size mid-transfer (declared $size, read $sent).",
                        )
                    }

                    // DRAIN BEFORE COMPLETING (RemEx-xrb2v). The bulk data frames go out on
                    // /ws/files and file_transfer_complete goes out on the control /ws — two
                    // sockets. TCP orders bytes within one connection, never between two, so
                    // announcing completion the instant the last frame is ENQUEUED lets the tiny
                    // completion overtake the still-in-flight bulk bytes. The PC then tears its sink
                    // down and finalizes a short or empty file, reporting "Transfer incomplete"
                    // while the data is still arriving.
                    //
                    // THE BACKPRESSURE WAIT ABOVE IS NOT THIS WAIT. It only blocks once outstanding
                    // unacked bytes exceed MAX_UNACKED_BYTES (8 MB), so every transfer smaller than
                    // that reached sendComplete without ever forcing an ack round trip. That inverse
                    // sizing is why the two sibling bugs looked like a flaky feature rather than a
                    // defect: large transfers incidentally survived because backpressure had already
                    // drained them, and small ones always failed.
                    //
                    // Third and last instance of the pattern, after RemEx-zd8ws (the C# sender) and
                    // RemEx-y6x6 (the Kotlin upload sender). Mirrors FileTransferEngine.kt's drain in
                    // runUpload. Never observed in the field on this path — the PC-side receiver is
                    // faster than the phone-side one, which is probably why it had not bitten yet.
                    //
                    // Placed AFTER input.use closes, unlike the engine's, so the source file handle
                    // is released rather than held open across a wait of unbounded length.
                    //
                    // No deadline, by design: up to 8 MB may still legitimately be draining, so any
                    // total budget safe on a slow link is useless as a backstop. A dead socket does
                    // not depend on one — HostSendSession.onChannelClosed cancels this job, and an
                    // ERROR frame cancels it too, so both failure paths break the wait.
                    //
                    // BOUNDED ON `sent`, NOT ON `size` (review). The peer's committedOffset can never
                    // exceed what was actually put on the wire, so bounding on a declared length that
                    // turned out to be larger waits forever — and there is deliberately no deadline
                    // here, so "forever" is exactly what it means. The reconcile above now rejects a
                    // mismatch before we ever get here; this bound is what makes the wait correct
                    // rather than merely usually-correct.
                    awaitAck(session.ackSignal) { session.committedOffset >= sent }

                    // java.util.Base64, NOT android.util.Base64, and only on this path (RemEx-xrb2v).
                    // This class's own doc says it is "pure logic over injected seams so it can be
                    // unit-tested against fakes" — and android.util.Base64 breaks that: unit tests run
                    // with isReturnDefaultValues, so encodeToString returns NULL, sendComplete's
                    // non-null parameter throws, and the completion is never sent. Every assertion
                    // about WHEN the completion goes out was therefore impossible to write, which is
                    // presumably why this sender went three beads without the drain its two siblings got.
                    //
                    // Safe: minSdk is 34 and java.util.Base64 is API 26+. Byte-identical output —
                    // both emit standard base64 with padding and no line wrapping (NO_WRAP is what
                    // the android call asked for).
                    val sha = JavaBase64.getEncoder().encodeToString(digest.digest())
                    sendComplete(transferId, sha)
                } catch (e: CancellationException) {
                    // RETHROWN, NOT REPORTED (review of RemEx-xrb2v). Cancellation is now this send's
                    // DESIGNED abort path — the drain below has no deadline and relies on
                    // onChannelClosed or an inbound ERROR frame cancelling this job. Since
                    // CancellationException is an Exception, the general handler below would have
                    // caught it and answered the peer with an ERROR frame reading "StandaloneCoroutine
                    // was cancelled", attributing the PC's own reported failure to an opaque
                    // sender-side fault — and swallowing the cancel so it never reached the scope.
                    // The finally still runs; unregisterSink and the map removal do not suspend.
                    throw e
                } catch (e: Exception) {
                    channel.sendFrame(
                        FileFrameEnvelope(FileFrameKinds.ERROR, transferId, error = e.message ?: "send failed"),
                        ByteArray(0),
                    )
                } finally {
                    channel.unregisterSink(transferId)
                    sendSessions.remove(transferId)
                }
            }

        // THE SINK GOES UP LAST, immediately before the start (review). Registering it at the top
        // reopened the very window the LAZY start closed: a frame arriving between registerSink and
        // the assignment still met `job?.cancel()` with a null job, so a PC that answered with ERROR
        // microseconds after file_transfer_ready got a silent no-op and left this send parked in a
        // drain that has no deadline. Nothing can reach the session before it can be cancelled now.
        channel.registerSink(transferId, session)

        // AND A FAILED START MUST NOT LEAK THE SESSION. start() returns false if the job was already
        // cancelled — a scope torn down during shutdown, say — and in that case the body never runs,
        // so neither does its `finally`. Without this the sink and the sendSessions entry would
        // outlive the transfer with nothing left to clear them.
        if (session.job?.start() != true) {
            channel.unregisterSink(transferId)
            sendSessions.remove(transferId)
        }
    }

    private fun handleComplete(req: JSONObject?) {
        req ?: return
        val transferId = req.optString("transferId")
        val expectedSha = if (req.has("sha256")) req.optString("sha256") else null
        // The push grant dies with its transfer, so a completed id cannot be replayed as a fresh
        // push later. Harmless for UPLOAD ids, which were never in the registry (RemEx-z6lh).
        pushConsent.release(transferId)
        val session = receiveSessions.remove(transferId) ?: return
        channel.unregisterSink(transferId)
        scope.launch {
            val result = session.finalizeAndCommit(expectedSha, facade)
            sendResult(transferId, result.verified, result.sha256, result.error)
        }
    }

    private fun handleControl(req: JSONObject?) {
        req ?: return
        val transferId = req.optString("transferId")
        when (req.optString("action")) {
            FileTransferControlActions.CANCEL, FileTransferControlActions.PAUSE -> {
                pushConsent.release(transferId)
                receiveSessions.remove(transferId)?.let {
                    channel.unregisterSink(transferId)
                    // Cancel deletes the partial; pause keeps it. Both stop the live session.
                    if (req.optString("action") == FileTransferControlActions.CANCEL) it.deleteStaging()
                    it.close()
                }
                sendSessions.remove(transferId)?.let {
                    channel.unregisterSink(transferId)
                    it.job?.cancel()
                }
            }
            FileTransferControlActions.RESUME -> { /* driven by a fresh offer with resumeRequested */ }
        }
    }

    private fun handleResult(req: JSONObject?) {
        req ?: return
        val transferId = req.optString("transferId")
        sendSessions.remove(transferId)?.let {
            channel.unregisterSink(transferId)
            it.job?.cancel()
        }
    }

    // ── Response builders (envelope + payload) ────────────────────────────────

    private fun sendReady(transferId: String, accepted: Boolean, startOffset: Long, declineReason: String?) {
        val payload =
            JSONObject().apply {
                put("transferId", transferId)
                put("accepted", accepted)
                put("startOffset", startOffset)
                if (declineReason != null) put("declineReason", declineReason)
            }
        sender.send(envelope("file_transfer_ready", "fileTransferReady", payload, v3 = true))
    }

    private fun sendComplete(transferId: String, sha256: String) {
        val payload =
            JSONObject().apply {
                put("transferId", transferId)
                put("sha256", sha256)
            }
        sender.send(envelope("file_transfer_complete", "fileTransferComplete", payload, v3 = true))
    }

    private fun sendResult(transferId: String, verified: Boolean, sha256: String?, error: String?) {
        val payload =
            JSONObject().apply {
                put("transferId", transferId)
                put("verified", verified)
                if (sha256 != null) put("sha256", sha256)
                if (error != null) put("error", error)
            }
        sender.send(envelope("file_transfer_result", "fileTransferResult", payload, v3 = true))
    }

    private fun rootJson(r: RootDescriptor): JSONObject =
        JSONObject().apply {
            put("rootId", r.rootId)
            put("displayName", r.displayName)
            put("isWritable", r.isWritable)
            put("canRename", r.canRename)
            put("canMove", r.canMove)
            put("canDelete", r.canDelete)
            put("canRemoveRoot", r.canRemoveRoot)
        }

    private fun envelope(type: String, payloadKey: String, payload: JSONObject, v3: Boolean): String =
        JSONObject().apply {
            put("type", type)
            if (v3) put("protocolVersion", 3)
            put(payloadKey, payload)
        }.toString()

    // ── Session state ─────────────────────────────────────────────────────────

    /** Receiver session (PC → Android). A [FileFrameSink] that writes data frames to a staging file. */
    private inner class HostReceiveSession(
        val transferId: String,
        val destRoot: String,
        val destRelativePath: String?,
        val fileName: String,
        val expectedSize: Long,
        val partial: File,
        val manifest: File,
        val digest: MessageDigest,
        var bytesReceived: Long,
        var lastAcked: Long,
        /**
         * Whether a same-named file in the destination is replaced (upload) or left alone so SAF
         * uniquifies the incoming one (push). See the commit site in [finalizeAndCommit].
         */
        val replaceExisting: Boolean,
    ) : FileFrameSink {
        private val raf = RandomAccessFile(partial, "rw").apply { seek(bytesReceived) }
        private val lock = Any()

        override fun onFrame(envelope: FileFrameEnvelope, payload: ByteArray) {
            if (envelope.kind != FileFrameKinds.DATA) return
            synchronized(lock) {
                try {
                    if (envelope.offset != bytesReceived) {
                        FileTransferChannelClient.sendError(transferId, "Out-of-order frame.")
                        deleteStaging()
                        receiveSessions.remove(transferId)
                        close()
                        return
                    }
                    // `>= 0`, not `> 0`, AND REVIEW CAUGHT WHY THAT MATTERS. A declared size of zero
                    // used to switch this ceiling OFF entirely, which was survivable only while
                    // nothing else trusted the number. Binding the size to consent (RemEx-ccqb) made
                    // zero a value the user could be shown and could approve — so a peer offering
                    // "holiday.jpg (0 B)", getting a grant for it, and then streaming without limit
                    // was the bead's own attack surviving at the one size it forgot to cover.
                    // Negative sizes are refused before a session is built, so this covers the rest.
                    if (expectedSize >= 0 && bytesReceived + payload.size > expectedSize) {
                        FileTransferChannelClient.sendError(transferId, "Overshot declared size.")
                        deleteStaging()
                        receiveSessions.remove(transferId)
                        close()
                        return
                    }
                    raf.write(payload)
                    digest.update(payload)
                    bytesReceived += payload.size
                    if (envelope.final || bytesReceived - lastAcked >= FileTransferLimits.ACK_INTERVAL_BYTES) {
                        lastAcked = bytesReceived
                        FileTransferChannelClient.sendAck(transferId, bytesReceived)
                    }
                } catch (e: Exception) {
                    FileTransferChannelClient.sendError(transferId, e.message ?: "write failed")
                }
            }
        }

        override fun onChannelClosed() {
            // Keep the partial + manifest for a later resume; just release the file handle.
            close()
            // Perf audit P0-7 review: unregister so this doesn't stay an orphaned sink forever if
            // the PC dies mid-push and never resumes or cancels. FileTransferChannelClient's idle
            // close never fires while any sink is registered, so leaving this one up would undo the
            // idle-close saving for the rest of the process's life. Safe to call even if the PC does
            // resume afterward: a resume re-registers a fresh session's sink under its own transferId.
            channel.unregisterSink(transferId)
        }

        suspend fun finalizeAndCommit(expectedSha: String?, facade: FileSystemFacade): TransferOutcome {
            synchronized(lock) {
                try { raf.fd.sync() } catch (e: Exception) { /* best-effort */ }
                try { raf.close() } catch (e: Exception) { /* ignore */ }
            }
            val actual = Base64.encodeToString(digest.digest(), Base64.NO_WRAP)
            val complete = expectedSize <= 0 || bytesReceived == expectedSize
            val matches = expectedSha.isNullOrEmpty() || actual == expectedSha
            if (!complete || !matches) {
                deleteStaging()
                // Post-consent and post-transfer: every byte arrived and the file still is not
                // there. The silence here was the longest of the lot (RemEx-gipu).
                if (!replaceExisting) reportRefusal(PushRefusal.CouldNotBeSaved)
                return TransferOutcome(false, actual, if (!complete) "Transfer incomplete." else "SHA-256 mismatch.")
            }
            // Commit the verified partial into the SAF destination.
            val parent = facade.resolve(destRoot, (destRelativePath ?: "").trim('/'))
            if (parent == null || !parent.canWrite) {
                deleteStaging()
                if (!replaceExisting) reportRefusal(PushRefusal.DestinationUnavailable)
                return TransferOutcome(false, actual, "Destination no longer writable.")
            }
            // **ONLY AN UPLOAD REPLACES (RemEx-h1p5).** SAF's createFile uniquifies a colliding name
            // by itself ("resume (1).pdf"); this delete exists to defeat that, which is right for an
            // upload — the PC user is looking at that folder and named that file, so replacing it is
            // what they asked for.
            //
            // A PUSH is the opposite situation and used to be unreachable, so this never applied to
            // one. Nobody chose the folder: the PC does not know it and the phone picks it, and the
            // consent prompt names the incoming files without ever saying where they will go. Deleting
            // a same-named file there would destroy something the user never mentioned — silently,
            // with no undo, and with no prompt at all for a device on remembered auto-accept. Letting
            // SAF uniquify costs an odd file name in a rare case; the alternative costs a document.
            if (replaceExisting) {
                val existing = parent.findChild(fileName)
                // Checked again here: a folder may have appeared since the offer, and delete() takes its tree.
                if (existing?.isDirectory == true) {
                    deleteStaging()
                    return TransferOutcome(false, actual, FOLDER_IN_THE_WAY_MESSAGE)
                }
                existing?.delete()
            }
            val target = parent.createFile("application/octet-stream", fileName)
            if (target == null) {
                deleteStaging()
                if (!replaceExisting) reportRefusal(PushRefusal.CouldNotBeSaved)
                return TransferOutcome(false, actual, "Could not create destination file.")
            }
            val ok =
                try {
                    partial.inputStream().use { input ->
                        facade.openOutput(target)?.use { out ->
                            input.copyTo(out, 65536)
                            true
                        } ?: false
                    }
                } catch (e: Exception) {
                    false
                }
            deleteStaging()
            if (!ok && !replaceExisting) reportRefusal(PushRefusal.CouldNotBeSaved)

            // A pushed file that lands says so (RemEx-pwkc). Until this, the ONLY outcome the phone
            // ever reported was failure: a file the user agreed to receive simply appeared somewhere
            // they were never told about, with nothing to open it from. target.name rather than the
            // offered fileName, because SAF uniquifies a collision and the user needs the name that
            // actually exists.
            //
            // Dispatched like the refusals, and for the same reason: this ends in a binder call, and
            // it must not be able to disturb the transfer result that follows it.
            if (ok && !replaceExisting) {
                val savedName = target.name
                val savedUri = target.contentUri
                scope.launch { onPushReceived(savedName, savedUri) }
            }

            return if (ok) TransferOutcome(true, actual, null)
            else TransferOutcome(false, actual, "Verified but could not be saved.")
        }

        fun deleteStaging() {
            try { partial.delete() } catch (e: Exception) {}
            try { manifest.delete() } catch (e: Exception) {}
        }

        fun close() {
            try { raf.close() } catch (e: Exception) {}
        }
    }

    /** Sender session (Android → PC). A [FileFrameSink] that consumes inbound ack frames. */
    private inner class HostSendSession(val transferId: String) : FileFrameSink {
        @Volatile var committedOffset: Long = 0L
        /**
         * Wakes the send loop when an ack lands. **[ACK_SIGNAL_CAPACITY] IS LOAD-BEARING — DO NOT
         * MAKE THIS A RENDEZVOUS** (review of RemEx-68wwl; extraction + coverage: RemEx-3uv7s).
         *
         * The capacity-1 buffer is what closes the gap between the sender evaluating its wait
         * condition (in [awaitAck]) and actually parking in `receive()`. On a real device the ack
         * arrives on the frame-reader thread; if it lands in that gap, `trySend` on a RENDEZVOUS
         * channel finds no waiter, returns false, and the token is dropped. The sender then parks
         * forever — and the peer, having nothing left to receive, never acks again. The transfer
         * freezes mid-file with no error on either side, which is the failure mode both waits here
         * exist to avoid.
         *
         * Every unit test would stay green through that change if it exercised the full send path:
         * under `Dispatchers.Unconfined` the ack is always delivered while the coroutine is already
         * suspended, and `trySend` to a waiting receiver succeeds on RENDEZVOUS too — the "token
         * arrives with nobody waiting" case is unreachable that way. [awaitAck] exists so that gap
         * can be driven directly instead: see its KDoc and
         * `ackSignalGap_conflatedDoesNotLoseATokenThatArrivesBeforeAnyoneParks` in
         * FileHostHandlerTest.kt, which covers what used to be a recorded, deliberate absence
         * (RemEx-68wwl) rather than an oversight.
         *
         * Conflation itself is safe for both consumers: each call into [awaitAck] is a
         * `while (!conditionMet()) receive()` re-check over a `@Volatile` field, so a stale token
         * just re-tests and re-parks. And no wakeup can be lost the other way either, because
         * `committedOffset` is written *before* `trySend` below.
         */
        val ackSignal = Channel<Unit>(ACK_SIGNAL_CAPACITY)
        var job: Job? = null

        override fun onFrame(envelope: FileFrameEnvelope, payload: ByteArray) {
            when (envelope.kind) {
                FileFrameKinds.ACK -> {
                    envelope.committedOffset?.let { committedOffset = it }
                    ackSignal.trySend(Unit)
                }
                FileFrameKinds.ERROR -> job?.cancel()
            }
        }

        override fun onChannelClosed() {
            job?.cancel()
        }
    }

    private data class TransferOutcome(val verified: Boolean, val sha256: String?, val error: String?)

    // ── Staging helpers (mirror TransferSessionManager) ───────────────────────

    private fun safeStem(transferId: String): String =
        buildString {
            for (c in transferId) append(if (c.isLetterOrDigit() || c == '-' || c == '_') c else '_')
        }

    private fun combineRelative(directory: String?, fileName: String): String {
        val dir = (directory ?: "").replace('\\', '/').trim('/')
        return if (dir.isEmpty()) fileName else "$dir/$fileName"
    }

    private fun manifestMatches(
        manifest: File,
        transferId: String,
        size: Long,
        fileName: String,
        destRoot: String,
    ): Boolean {
        if (!manifest.exists()) return false
        return try {
            val obj = JSONObject(manifest.readText())
            obj.optString("transferId") == transferId &&
                obj.optLong("expectedSize") == size &&
                obj.optString("fileName") == fileName &&
                obj.optString("destRoot") == destRoot
        } catch (e: Exception) {
            false
        }
    }

    private fun writeManifest(
        manifest: File,
        transferId: String,
        size: Long,
        fileName: String,
        destRoot: String,
        destRelativePath: String?,
    ) {
        try {
            val obj =
                JSONObject().apply {
                    put("transferId", transferId)
                    put("expectedSize", size)
                    put("fileName", fileName)
                    put("destRoot", destRoot)
                    if (destRelativePath != null) put("destRelativePath", destRelativePath)
                    put("createdUtc", System.currentTimeMillis())
                }
            manifest.writeText(obj.toString())
        } catch (e: Exception) {
            // best-effort: a missing manifest just forces a fresh (offset 0) transfer next time.
        }
    }

    /** Sweeps staging partials/manifests older than [maxAgeMs] (plan §1.3: 7-day cleanup). */
    fun cleanupOrphans(maxAgeMs: Long) {
        val cutoff = System.currentTimeMillis() - maxAgeMs
        stagingDir.listFiles()?.forEach { f ->
            if (f.isFile && f.lastModified() < cutoff) {
                try { f.delete() } catch (e: Exception) {}
            }
        }
    }
}
