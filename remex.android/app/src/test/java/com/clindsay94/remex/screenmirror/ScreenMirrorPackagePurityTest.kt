package com.clindsay94.remex.screenmirror

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/** The screenmirror package is the session logic tested on the JVM; Android wiring lives in `service`. */
class ScreenMirrorPackagePurityTest {
    @Test
    fun screenmirrorPackage_hasNoAndroidImports() {
        val files =
            File("src/main/java/com/clindsay94/remex/screenmirror")
                .listFiles { f -> f.extension == "kt" }
                .orEmpty()
                .toList()
        assertTrue("the scan found no files", files.isNotEmpty())
        val offenders = files.filter { f -> f.readLines().any { it.trim().startsWith("import android.") } }.map { it.name }
        assertTrue("android imports in $offenders", offenders.isEmpty())
    }
}
