package com.clindsay94.remex.ui.screens

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** The B-T6 string table: every key the screen share UI uses is in the hand-written English file. */
class ScreenShareStringsTest {
    private val keys =
        listOf(
            "tile_show_on_pc_label",
            "home_pc_share_screen",
            "home_pc_sharing_screen",
            "screen_share_stop",
            "screen_share_consent_title",
            "screen_share_consent_body",
            "screen_share_consent_low_battery",
            "screen_share_consent_allow",
            "screen_share_consent_deny",
            "screen_share_request_notification_title",
            "screen_share_request_notification_text",
            "screen_share_active_notification_title",
            "screen_share_channel_name",
            "screen_share_channel_description",
            "settings_tab_screen_sharing",
            "screen_share_quality_title",
            "screen_share_quality_sharp",
            "screen_share_quality_balanced",
            "screen_share_quality_battery",
            "screen_share_pick_app_title",
            "screen_share_pick_app_summary",
            "screen_share_keep_on_title",
            "screen_share_keep_on_summary",
            "screen_share_ended_locked",
            "screen_share_ended_battery",
            "screen_share_ended_hot",
            "screen_share_ended_disconnected",
            "screen_share_not_connected",
            "screen_share_unsupported",
            "screen_share_pc_no_answer",
        )

    @Test
    fun everyKeyExists_inValues() {
        assertTrue("the key list is empty", keys.isNotEmpty())
        val xml = File("src/main/res/values/strings.xml").readText()
        val defined = Regex("""<string\s+name="([^"]+)"""").findAll(xml).map { it.groupValues[1] }.toSet()
        assertTrue("strings.xml parsed to nothing", defined.isNotEmpty())
        val missing = keys.filterNot { it in defined }
        assertTrue("missing from values/strings.xml: $missing", missing.isEmpty())
    }
}
