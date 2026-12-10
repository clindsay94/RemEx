package com.clindsay94.remex.tile

import android.app.PendingIntent
import android.content.Intent
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import com.clindsay94.remex.MainActivity
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.screenmirror.MirrorState
import com.clindsay94.remex.service.ScreenMirror
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

/**
 * "Show on PC" (RemEx-lycq5): offers this phone's screen to the connected PC and opens RemEx, where
 * Android's capture dialog follows. Active while a share runs, when a tap stops it.
 */
class RemexShowOnPcTileService : TileService() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var listenJob: Job? = null

    override fun onClick() {
        super.onClick()
        // Unlock first: the share shows everything on the phone, so a bystander must not start it.
        if (isLocked) unlockAndRun { toggle() } else toggle()
    }

    private fun toggle() {
        if (ScreenMirror.state.value !is MirrorState.Idle) {
            ScreenMirror.stopFromPhone()
            return
        }
        ScreenMirror.offerFromPhone(this)
        if (!RemexClientManager.isConnected.value) return
        // RemEx in front, so the PC's answer goes straight to Android's dialog.
        val open =
            PendingIntent.getActivity(
                this,
                OPEN_REQUEST_CODE,
                Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
                PendingIntent.FLAG_IMMUTABLE,
            )
        startActivityAndCollapse(open)
    }

    override fun onStartListening() {
        super.onStartListening()
        listenJob?.cancel()
        listenJob =
            serviceScope.launch {
                combine(RemexClientManager.isConnected, ScreenMirror.state) { connected, state -> connected to state }
                    .collect { (connected, state) ->
                        // qsTile goes null if the panel closed; updating a dead tile would NPE.
                        val tile = qsTile ?: return@collect
                        tile.state = if (connected && state !is MirrorState.Idle) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
                        tile.label = getString(R.string.tile_show_on_pc_label)
                        tile.updateTile()
                    }
            }
    }

    override fun onStopListening() {
        listenJob?.cancel()
        listenJob = null
        super.onStopListening()
    }

    override fun onDestroy() {
        serviceScope.cancel()
        super.onDestroy()
    }

    private companion object {
        const val OPEN_REQUEST_CODE = 0x6100_0002
    }
}
