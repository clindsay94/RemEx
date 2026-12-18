package com.clindsay94.remex.screenmirror

/** Where RemEx PC control stands: off in Android's Accessibility settings, on but not yet bound, or running. */
enum class ControlServiceStatus { NOT_ENABLED, ENABLED_NOT_RUNNING, CONNECTED }

object ControlServiceStatusResolver {
    /**
     * [enabledServices] is `Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES`: colon-separated `pkg/cls` entries, where
     * `cls` may be written `.relative.Cls` against `pkg`. A bound service wins whatever the setting says.
     */
    fun resolve(connected: Boolean, enabledServices: String?, packageName: String, className: String): ControlServiceStatus =
        when {
            connected -> ControlServiceStatus.CONNECTED
            isListed(enabledServices, packageName, className) -> ControlServiceStatus.ENABLED_NOT_RUNNING
            else -> ControlServiceStatus.NOT_ENABLED
        }

    private fun isListed(enabledServices: String?, packageName: String, className: String): Boolean =
        enabledServices.orEmpty().split(':').any { entry ->
            val slash = entry.indexOf('/')
            if (slash <= 0) return@any false
            val pkg = entry.substring(0, slash).trim()
            val cls = entry.substring(slash + 1).trim()
            val fullClass = if (cls.startsWith('.')) pkg + cls else cls
            pkg == packageName && fullClass == className
        }
}
