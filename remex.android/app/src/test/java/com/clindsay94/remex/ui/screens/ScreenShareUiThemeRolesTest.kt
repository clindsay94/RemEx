package com.clindsay94.remex.ui.screens

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** The screen share UI takes every colour from MaterialTheme.colorScheme, so it holds under seed, dynamic and static themes. */
class ScreenShareUiThemeRolesTest {
    private val files =
        listOf(
            "src/main/java/com/clindsay94/remex/ui/components/PhoneScreenConsentHost.kt",
            "src/main/java/com/clindsay94/remex/ui/screens/HomeScreenShareCard.kt",
            "src/main/java/com/clindsay94/remex/ui/screens/ScreenSharingSettingsTab.kt",
        )

    private val literal =
        Regex("""Color\(\s*0x|Color\(\s*\d|Color\(\s*red\s*=|Color\.(Red|Green|Blue|Black|White|Gray|DarkGray|LightGray|Yellow|Cyan|Magenta)\b""")

    @Test
    fun newUiFiles_haveNoColorLiterals() {
        val sources = files.map { File(it) }
        assertTrue("missing: ${sources.filterNot { it.isFile }}", sources.all { it.isFile })
        val lines = sources.flatMap { f -> f.readLines().mapIndexed { i, line -> "${f.name}:${i + 1}" to line } }
        assertTrue("the scan read nothing", lines.isNotEmpty())
        val hits = lines.filter { (_, line) -> literal.containsMatchIn(line) }.map { it.first }
        assertTrue("colour literals at $hits", hits.isEmpty())
    }
}
