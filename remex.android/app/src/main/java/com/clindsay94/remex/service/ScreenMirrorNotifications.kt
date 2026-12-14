package com.clindsay94.remex.service

import android.Manifest
import android.annotation.SuppressLint
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.clindsay94.remex.MainActivity
import com.clindsay94.remex.R
import com.clindsay94.remex.screenmirror.MirrorConsentPrompt
import com.clindsay94.remex.screenmirror.ScreenMirrorController
import com.clindsay94.remex.ui.screens.ScreenShareOpenRequests

/** The screen share channel and the "PC wants to see your screen" notification (plan B-T6). */
internal object ScreenMirrorNotifications {
    const val CHANNEL_ID = "remex_screen_share"
    private const val REQUEST_NOTIFICATION_ID = 1202
    private const val REQUEST_OPEN = 0x6100_0001

    // HIGH so a request from the PC heads up while RemEx is in the background; the ongoing share
    // notification on the same channel is silent.
    fun ensureChannel(context: Context) {
        val channel =
            NotificationChannel(
                CHANNEL_ID,
                context.getString(R.string.screen_share_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ).apply {
                description = context.getString(R.string.screen_share_channel_description)
                setShowBadge(false)
            }
        context.getSystemService(NotificationManager::class.java)?.createNotificationChannel(channel)
    }

    /** Opens MainActivity on the consent step for [prompt]; nothing shows on the lock screen. */
    fun postRequest(context: Context, prompt: MirrorConsentPrompt): Boolean {
        ensureChannel(context)
        val open =
            PendingIntent.getActivity(
                context,
                REQUEST_OPEN,
                Intent(context, MainActivity::class.java).apply {
                    flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
                    putExtra(ScreenShareOpenRequests.EXTRA_REQUEST_ID, prompt.requestId)
                },
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
            )
        val notification =
            NotificationCompat.Builder(context, CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(context.getString(R.string.screen_share_request_notification_title, prompt.pcName))
                .setContentText(context.getString(R.string.screen_share_request_notification_text))
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .setVisibility(NotificationCompat.VISIBILITY_SECRET)
                .setAutoCancel(true)
                .setTimeoutAfter(ScreenMirrorController.CONSENT_BUDGET_MS)
                .setContentIntent(open)
                .build()
        return notify(context, notification)
    }

    fun cancelRequest(context: Context) {
        NotificationManagerCompat.from(context).cancel(REQUEST_NOTIFICATION_ID)
    }

    private fun canPost(context: Context): Boolean =
        ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED &&
            NotificationManagerCompat.from(context).areNotificationsEnabled()

    // The guard is the first line; lint cannot see through canPost() (the RemEx-cljx note).
    @SuppressLint("MissingPermission")
    private fun notify(context: Context, notification: android.app.Notification): Boolean {
        if (!canPost(context)) return false
        return try {
            NotificationManagerCompat.from(context).notify(REQUEST_NOTIFICATION_ID, notification)
            true
        } catch (e: SecurityException) {
            Log.w("ScreenMirrorNotifications", "Posting the screen share request was refused.", e)
            false
        }
    }
}
