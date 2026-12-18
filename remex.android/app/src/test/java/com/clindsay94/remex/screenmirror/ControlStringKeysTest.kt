package com.clindsay94.remex.screenmirror

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** The retired disclosure keys stay gone, and every locale carries the new ones (the fill script writes English). */
class ControlStringKeysTest {
    private val retired =
        listOf(
            "screen_control_disclosure_does",
            "screen_control_disclosure_never",
            "screen_control_disclosure_off",
            "screen_control_disclosure_next",
            "remex_control_service_description",
        )
    private val current =
        listOf(
            "screen_control_disclosure_uses",
            "screen_control_disclosure_data",
            "screen_control_disclosure_turn_off",
            "screen_control_disclosure_settings_next",
            "remex_control_service_details",
            "home_pc_control_offer_summary",
            "screen_control_starting_title",
            "screen_control_starting_summary",
        )

    private fun mainDir(): File =
        listOf(File("src/main"), File("app/src/main")).firstOrNull { it.isDirectory } ?: error("src/main not found")

    private fun stringFiles(): List<File> =
        File(mainDir(), "res").listFiles { f -> f.isDirectory && f.name.startsWith("values") }.orEmpty()
            .map { File(it, "strings.xml") }.filter { it.isFile }

    // `name="key"` exactly; a plain substring check would let "x_next" hide inside "x_settings_next".
    private fun defines(text: String, key: String) = text.contains("name=\"$key\"")

    @Test
    fun retiredKeys_appearInNoStringsFile() {
        val files = stringFiles()
        assertTrue("no strings.xml found", files.isNotEmpty())
        assertTrue("expected the default and locale files, got ${files.size}", files.size > 1)
        for (file in files) {
            val text = file.readText()
            for (key in retired) assertTrue("${file.parentFile.name} still defines $key", !defines(text, key))
        }
    }

    @Test
    fun retiredKeys_areNotReferencedInMainSources() {
        val sources = mainDir().walk().filter { it.isFile && (it.extension == "kt" || it.extension == "xml") }.toList()
        assertTrue("scanned no main sources", sources.any { it.extension == "kt" } && sources.any { it.extension == "xml" })
        for (file in sources) {
            val text = file.readText()
            for (key in retired) {
                val ref = Regex("""(?<![A-Za-z0-9_])${Regex.escape(key)}(?![A-Za-z0-9_])""")
                assertTrue("${file.name} still references $key", !ref.containsMatchIn(text))
            }
        }
    }

    @Test
    fun newKeys_existInEveryLocaleFile() {
        val files = stringFiles()
        assertTrue("no strings.xml found", files.isNotEmpty())
        val locales = files.filter { it.parentFile.name != "values" && it.parentFile.name.startsWith("values-") }
        assertTrue("locale files not found", locales.isNotEmpty())
        val withStrings = files.filter { it.readText().contains("<string ") }
        assertTrue("default strings missing", withStrings.any { it.parentFile.name == "values" })
        for (file in withStrings) {
            val text = file.readText()
            for (key in current) assertTrue("${file.parentFile.name} is missing $key", defines(text, key))
        }
    }
}
