package com.clindsay94.remex.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.IBinder
import androidx.core.app.NotificationCompat
import com.clindsay94.remex.MainActivity
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.data.SettingsManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

class RemexConnectionService : Service() {

    companion object {
        private const val CHANNEL_ID = "remex_connection"
        private const val NOTIFICATION_ID = 1001

        fun start(context: Context) {
            val intent = Intent(context, RemexConnectionService::class.java)
            context.startForegroundService(intent)
        }

        fun stop(context: Context) {
            val intent = Intent(context, RemexConnectionService::class.java)
            context.stopService(intent)
        }

        /**
         * Whether the keepalive is up in this process: set once it is actually in the foreground,
         * cleared when it is destroyed. Read by the idle teardown (RemEx-9yei0), which has nothing to
         * stop, and nothing to restore later, when the service never started.
         */
        @Volatile
        var isRunning = false
            private set

        internal fun keepaliveHasWork(host: String, userDisconnected: Boolean): Boolean =
            host.isNotBlank() && !userDisconnected
    }

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var notificationJob: Job? = null
    private var hostMonitorJob: Job? = null

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
        AndroidFileTransferHost.start(this)
        // Drive widget telemetry caching from the service too, so home-screen widgets keep
        // refreshing even when the app UI is closed (or the process was relaunched by the
        // sticky service without MainActivity ever starting).
        com.clindsay94.remex.widget.WidgetDataCache.startCaching(applicationContext)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        // A sticky restart recreates only this service, so nothing else has set the manager up
        // (RemEx-ctcxv.17). Idempotent when the app already did.
        RemexClientManager.initialize(applicationContext)
        val notification = buildNotification(isConnected = RemexClientManager.isConnected.value)

        try {
            startForeground(
                NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
            isRunning = true
        } catch (e: SecurityException) {
            android.util.Log.w("RemexService", "Cannot start foreground service (missing permissions), connection will work without background persistence", e)
            stopSelf()
            return START_NOT_STICKY
        } catch (e: Exception) {
            android.util.Log.e("RemexService", "Foreground service start failed", e)
            stopSelf()
            return START_NOT_STICKY
        }

        // Update notification when connection state changes
        notificationJob?.cancel()
        val nm = getSystemService(NotificationManager::class.java)
        notificationJob = serviceScope.launch {
            RemexClientManager.isConnected.collect { connected ->
                try {
                    nm?.notify(NOTIFICATION_ID, buildNotification(isConnected = connected))
                } catch (e: Exception) {
                    android.util.Log.e("RemexService", "Failed to update notification", e)
                }
            }
        }

        hostMonitorJob?.cancel()
        val settingsManager = SettingsManager(applicationContext)
        hostMonitorJob = serviceScope.launch {
            val disconnected = RemexClientManager.awaitUserDisconnected()
            settingsManager.hostFlow.collect { host ->
                if (!keepaliveHasWork(host, disconnected)) {
                    stopSelf()
                }
            }
        }

        return START_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onDestroy() {
        isRunning = false
        AndroidFileTransferHost.stop()
        serviceScope.cancel()
        super.onDestroy()
    }

    private fun createNotificationChannel() {
        val channel = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.notification_channel_name),
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            description = getString(R.string.notification_channel_description)
            setShowBadge(false)
        }
        val nm = getSystemService(NotificationManager::class.java)
        nm?.createNotificationChannel(channel)
    }

    private fun buildNotification(isConnected: Boolean): Notification {
        val tapIntent = Intent(this, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP
        }
        val pendingIntent = PendingIntent.getActivity(
            this, 0, tapIntent, PendingIntent.FLAG_IMMUTABLE
        )

        val title = try {
            if (isConnected) getString(R.string.notification_title_connected) else getString(R.string.notification_title_connecting)
        } catch (e: Exception) {
            if (isConnected) "Connected to PC" else "Connecting…"
        }

        val text = try {
            if (isConnected) getString(R.string.notification_text_connected) else getString(R.string.notification_text_connecting)
        } catch (e: Exception) {
            if (isConnected) "RemEx is running in the background" else "Maintaining connection"
        }

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(text)
            .setOngoing(true)
            .setSilent(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(pendingIntent)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .build()
    }
}
