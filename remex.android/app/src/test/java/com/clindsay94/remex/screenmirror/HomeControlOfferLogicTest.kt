package com.clindsay94.remex.screenmirror

import com.clindsay94.remex.ui.screens.HomeControlOfferLogic
import org.junit.Assert.assertEquals
import org.junit.Test

class HomeControlOfferLogicTest {
    // (buildEnabled, consented, dismissed) -> visible, spelled out so the test does not restate the rule.
    private val rows =
        listOf(
            Triple(false, false, false) to false,
            Triple(false, false, true) to false,
            Triple(false, true, false) to false,
            Triple(false, true, true) to false,
            Triple(true, false, false) to true,
            Triple(true, false, true) to false,
            Triple(true, true, false) to false,
            Triple(true, true, true) to false,
        )

    @Test
    fun truthTable() {
        assertEquals(8, rows.size)
        for ((input, expected) in rows) {
            val (build, consented, dismissed) = input
            assertEquals(
                "build=$build consented=$consented dismissed=$dismissed",
                expected,
                HomeControlOfferLogic.visible(build, consented, dismissed),
            )
        }
    }
}
