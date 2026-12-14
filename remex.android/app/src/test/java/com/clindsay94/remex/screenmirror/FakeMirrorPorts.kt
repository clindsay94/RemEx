package com.clindsay94.remex.screenmirror

import org.json.JSONObject

class FakeClock {
    var now = 1_000_000L
}

class FakeScheduler(private val clock: FakeClock) : MirrorScheduler {
    private class Task(val at: Long, val block: () -> Unit) {
        var cancelled = false
    }

    private val tasks = mutableListOf<Task>()

    override fun after(ms: Long, block: () -> Unit): MirrorScheduler.Cancel {
        val task = Task(clock.now + ms, block)
        tasks += task
        return MirrorScheduler.Cancel { task.cancelled = true }
    }

    fun advanceBy(ms: Long) {
        val target = clock.now + ms
        while (true) {
            val next = tasks.filter { !it.cancelled && it.at <= target }.minByOrNull { it.at } ?: break
            tasks.remove(next)
            clock.now = next.at
            next.block()
        }
        clock.now = target
    }
}

class FakeSender : MirrorControlSender {
    val sent = mutableListOf<JSONObject>()
    var accept = true

    override fun send(json: String): Boolean {
        if (!accept) return false
        sent += JSONObject(json)
        return true
    }

    fun ofType(type: String): List<JSONObject> = sent.filter { it.getString("type") == type }

    fun responses(): List<JSONObject> = ofType(PhoneScreenWire.RESPONSE).map { it.getJSONObject("phoneScreenResponse") }

    fun states(): List<JSONObject> = ofType(PhoneScreenWire.STATE).map { it.getJSONObject("phoneScreenState") }

    fun stopped(): List<JSONObject> = states().filter { it.getString("state") == "stopped" }

    fun offers(): List<JSONObject> = ofType(PhoneScreenWire.OFFER).map { it.getJSONObject("phoneScreenOffer") }
}

class FakeDevice : MirrorDevice {
    var locked = false
    var battery = 80
    var charging = false
    var encoder = true

    override fun isLocked() = locked

    override fun batteryPercent() = battery

    override fun isCharging() = charging

    override fun hasEncoder() = encoder
}

class FakePrompter : MirrorConsentPrompter {
    val shown = mutableListOf<MirrorConsentPrompt>()
    val dismissed = mutableListOf<String>()
    var noAnswer = 0

    override fun show(p: MirrorConsentPrompt) {
        shown += p
    }

    override fun dismiss(requestId: String) {
        dismissed += requestId
    }

    override fun showPcDidNotAnswer() {
        noAnswer++
    }
}

class FakeCapture : MirrorCapture {
    data class Start(val sessionId: String, val token: String, val pickOneApp: Boolean, val limits: MirrorLimits)

    val starts = mutableListOf<Start>()
    var stops = 0
    var keyframes = 0
    val tunes = mutableListOf<Pair<Int, Int>>()
    val stepDowns = mutableListOf<MirrorPreset>()
    val capabilityChanges = mutableListOf<MirrorCapabilities>()

    override fun capabilitiesChanged(capabilities: MirrorCapabilities) {
        capabilityChanges += capabilities
    }

    override fun start(sessionId: String, token: String, pickOneApp: Boolean, limits: MirrorLimits) {
        starts += Start(sessionId, token, pickOneApp, limits)
    }

    override fun stop() {
        stops++
    }

    override fun requestKeyframe() {
        keyframes++
    }

    override fun tune(fps: Int, bitrateKbps: Int) {
        tunes += fps to bitrateKbps
    }

    override fun stepDown(to: MirrorPreset) {
        stepDowns += to
    }
}

class FakeSettings : MirrorSettings {
    var pickOneApp = false

    override fun pickOneApp() = pickOneApp
}

/** Build switch on; [available] stands for `screen_pc_may_control`. */
class FakeControlStatus : MirrorControlStatus {
    var available = false
    var serviceConnected = true

    override fun capabilities(scope: CapturedScope): MirrorCapabilities =
        mirrorCapabilities(buildEnabled = true, pcMayControl = available, serviceConnected = serviceConnected, scope = scope)
}

class FakeMirrorPorts {
    val clock = FakeClock()
    val scheduler = FakeScheduler(clock)
    val sender = FakeSender()
    val device = FakeDevice()
    val prompter = FakePrompter()
    val capture = FakeCapture()
    val settings = FakeSettings()
    val controlStatus = FakeControlStatus()
    private var offerCounter = 0

    fun controller(): ScreenMirrorController =
        ScreenMirrorController(
            sender = sender,
            device = device,
            prompter = prompter,
            capture = capture,
            scheduler = scheduler,
            settings = settings,
            controlStatus = controlStatus,
            clock = { clock.now },
            newOfferId = { "offer-${++offerCounter}" },
        )

    companion object {
        fun requestJson(
            requestId: String = "r1",
            inReplyTo: String? = null,
            streamToken: String = "tok-1",
            pcName: String = "Desk PC",
            wantsControl: Boolean = false,
            maxFps: Int = 30,
            maxLongEdge: Int = 1280,
            bitrateKbps: Int = 4000,
        ): String {
            val body =
                JSONObject()
                    .put("requestId", requestId)
                    .put("streamToken", streamToken)
                    .put("pcName", pcName)
                    .put("wantsControl", wantsControl)
                    .put("maxFps", maxFps)
                    .put("maxLongEdge", maxLongEdge)
                    .put("bitrateKbps", bitrateKbps)
            if (inReplyTo != null) body.put("inReplyTo", inReplyTo)
            return JSONObject()
                .put("type", PhoneScreenWire.REQUEST)
                .put("protocolVersion", 2)
                .put("phoneScreenRequest", body)
                .toString()
        }

        fun sessionJson(type: String, slot: String, sessionId: String, extra: JSONObject.() -> Unit = {}): String =
            JSONObject()
                .put("type", type)
                .put("protocolVersion", 2)
                .put(slot, JSONObject().put("sessionId", sessionId).apply(extra))
                .toString()
    }
}
