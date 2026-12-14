import com.android.build.api.artifact.SingleArtifact
import com.android.build.api.variant.VariantOutputConfiguration
import com.android.build.api.variant.impl.VariantOutputImpl
import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import java.io.ByteArrayOutputStream
import java.security.MessageDigest
import java.util.Properties
import java.util.zip.ZipFile
import javax.inject.Inject

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
    id("kotlin-parcelize")
}
val repoRootDir: File = rootProject.projectDir.parentFile
val remexAndroidApplicationId = "com.clindsay94.remex"
val remexCoreProjectDirLocal = File(repoRootDir, "remex.core")
val androidLocalProperties = Properties().apply {
    rootProject.file("local.properties").takeIf { it.exists() }?.inputStream()?.use(::load)
}
// PC control of the phone (phone-window phase 2). -Premex.control=false builds an APK with no
// accessibility service at all: the controlOff overlay below removes it from the merged manifest.
val remexControlEnabled = (findProperty("remex.control") ?: "true").toString().toBoolean()

// ── Version management ──────────────────────────────────────────────────────
// Source of truth: app/version.properties (tracked in git).
// - remexFreshAssembleRelease  → builds with current version, no changes.
// - remexPublishRelease        → bumps versionCode+1, PATCH+1 (3.1.0 → 3.1.1),
//                                writes back to version.properties, then builds.
val versionPropsFile = file("version.properties")
val versionProps = Properties().apply {
    if (versionPropsFile.exists()) versionPropsFile.inputStream().use(::load)
}

var remexVersionCode = versionProps.getProperty("versionCode", "1").toInt()
var remexVersionName: String? = versionProps.getProperty("versionName", "1.0.0")

val isPublishBuild = gradle.startParameter.taskNames.any {
    it.contains("remexPublishRelease", ignoreCase = true)
}

if (isPublishBuild) {
    remexVersionCode += 1
    val parts = remexVersionName?.split(".")?.toMutableList() ?: mutableListOf("1", "0", "0")
    if (parts.size >= 3) {
        parts[2] = (parts[2].toInt() + 1).toString()
    }
    remexVersionName = parts.joinToString(".")

    versionProps.setProperty("versionCode", remexVersionCode.toString())
    versionProps.setProperty("versionName", remexVersionName)
    versionPropsFile.writer().use { w ->
        w.write("versionCode=$remexVersionCode\n")
        w.write("versionName=$remexVersionName\n")
    }
    logger.lifecycle("remexPublishRelease: version bumped to $remexVersionName (versionCode=$remexVersionCode)")
}
// ─────────────────────────────────────────────────────────────────────────────

// ── Build id ────────────────────────────────────────────────────────────────
// An identity for THIS BUILD, distinct from versionName. NOT a version bump:
// versionCode and versionName above are untouched and stay Connor's call.
//
// WHY: both heads shipped 2.4.0 for months, so the version number could not tell two binaries
// apart — which is exactly when "is the fix in this build?" starts getting asked and cannot be
// answered. On the PC that question was settled twice by comparing a file timestamp against a
// commit timestamp, and one of those answers was wrong.
//
// SAME SHAPE AS THE DESKTOP (build/BuildId.targets, RemEx-2ckhm): seven hex for the short commit
// sha, and when the working tree has uncommitted changes, "+" and four more characters. Read the
// SHA HALF when comparing the phone against the PC — that half is git's and is identical on both.
// The four characters after "+" are computed independently on each platform and are only
// comparable against other builds of the SAME platform. Unifying them would mean reimplementing
// one build system's hash in the other for a suffix that only ever distinguishes local rebuilds.
//
// A VALUE SOURCE, NOT A BARE exec: org.gradle.configuration-cache is on (gradle.properties:17), so
// shelling out at configuration time has to go through an interface Gradle can track, or the cache
// is either poisoned or silently disabled. It also re-runs each build to decide whether the cached
// configuration is still valid, which is precisely the invalidation this wants — a new commit
// changes the id, which changes BuildConfig, which rebuilds.
abstract class RemexBuildIdSource : ValueSource<String, RemexBuildIdSource.Params> {
    interface Params : ValueSourceParameters {
        val repoRoot: Property<String>
    }

    @get:Inject
    abstract val execOperations: ExecOperations

    override fun obtain(): String {
        val sha = git("rev-parse", "--short=7", "HEAD")?.trim().orEmpty()
        // No git, no .git, a source drop, a build agent without git on PATH: all of these are facts
        // about the MACHINE, not the build, and none of them may fail the build. The About screen
        // hides the row instead.
        if (sha.isEmpty()) return UNKNOWN

        val status = git("status", "--porcelain") ?: return sha
        if (status.isBlank()) return sha

        // String.hashCode is SPECIFIED by the JVM and stable across runs and machines, unlike
        // .NET's, which is randomised per process — the desktop side needs MSBuild's
        // StableStringHash for the same reason this needs nothing special.
        return sha + "+" + String.format("%08x", status.hashCode()).substring(0, 4)
    }

    private fun git(vararg args: String): String? = try {
        val out = ByteArrayOutputStream()
        val result = execOperations.exec {
            commandLine(listOf("git", "-C", parameters.repoRoot.get()) + args)
            standardOutput = out
            errorOutput = ByteArrayOutputStream()
            isIgnoreExitValue = true
        }
        if (result.exitValue == 0) out.toString(Charsets.UTF_8.name()) else null
    } catch (_: Exception) {
        // Deliberately broad. The failure modes here are "git is not installed", "git is not on
        // PATH for this user", "the process could not be started at all" — an open-ended set whose
        // only correct handling is identical, and none of which is worth a stack trace in a build log.
        null
    }

    companion object {
        const val UNKNOWN = "unknown"
    }
}

val remexBuildId: String = providers.of(RemexBuildIdSource::class.java) {
    parameters.repoRoot.set(repoRootDir.absolutePath)
}.get()
// ─────────────────────────────────────────────────────────────────────────────

android {
    namespace = remexAndroidApplicationId
    //noinspection GradleDependency
    compileSdk = 37

    defaultConfig {
        applicationId = remexAndroidApplicationId
        // UIDT (User-Initiated Data Transfer) jobs require API 34; the file-transfer lifetime moved
        // off the dataSync foreground service onto UIDT jobs, so 34 is the floor (RemEx-gvbq).
        minSdk = 34
        targetSdk = 37
        //noinspection OldTargetApi
        versionCode = remexVersionCode
        versionName = remexVersionName

        // Which BUILD, as opposed to which release. See the RemexBuildIdSource block above.
        buildConfigField("String", "BUILD_ID", "\"$remexBuildId\"")
        buildConfigField("boolean", "CONTROL_ENABLED", remexControlEnabled.toString())

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"

        ndk {
            abiFilters += listOf("arm64-v8a")
        }
    }
    signingConfigs {
        getByName("debug") {
            // Use a local copy of the debug keystore to avoid 'other has different root' error on Windows
            // when the project is on a different drive than the default C:\Users\...\.android\debug.keystore.
            val localDebugKeystore = file("debug.keystore")
            if (localDebugKeystore.exists()) {
                storeFile = localDebugKeystore
            }
        }
        create("release") {
            storeFile =
                androidLocalProperties.getProperty("remex.signing.storeFile")?.let { file(it) }
            storePassword = androidLocalProperties.getProperty("remex.signing.storePassword")
            keyAlias = androidLocalProperties.getProperty("remex.signing.keyAlias")
            keyPassword = androidLocalProperties.getProperty("remex.signing.keyPassword")
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            // Use the real release keystore when configured in local.properties;
            // fall back to debug signing for local test builds without secrets.
            signingConfig = if (androidLocalProperties.getProperty("remex.signing.storeFile") != null)
                signingConfigs.getByName("release")
            else
                signingConfigs.getByName("debug")
            ndk { debugSymbolLevel = "FULL" }
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
        // The androidTest target (RemEx-3dvre). Release minus R8: a minified app strips or renames
        // the composables the tests call, and ui-test-manifest (the ComponentActivity the Compose
        // rule launches) must never ship in release. The ".instrumented" suffix installs it beside
        // the real app, so connectedInstrumentedAndroidTest can't replace or uninstall it (and its
        // pairings) on a daily-driver phone.
        create("instrumented") {
            initWith(getByName("release"))
            isMinifyEnabled = false
            isShrinkResources = false
            applicationIdSuffix = ".instrumented"
            matchingFallbacks += listOf("release")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlin {
        compilerOptions {
            jvmTarget.set(JvmTarget.JVM_17)
            freeCompilerArgs.add("-Xannotation-default-target=param-property")
        }
    }
    buildFeatures {
        compose = true
        viewBinding = true
        buildConfig = true
    }
    packaging {
        jniLibs {
            useLegacyPackaging = false
        }
    }
    // Keep only the locales the app itself ships (perf audit P3-30). Without this, resources.arsc
    // carries every library translation (~87 locales). The list is every res/values-<locale> folder
    // with a strings.xml, so a language added by scripts/import_play_translations.py (RemEx-fwhqw)
    // ships without editing this; AppLanguagesTest keeps res/xml/locales_config.xml in step.
    // Hebrew and Indonesian are "iw"/"in" on disk (legacy codes) but "he"/"id" in locales_config,
    // so both forms are listed. "pt" keeps library strings that only ship values-pt, which a pt-BR
    // device falls back to. listFiles() is a tracked configuration-cache input, so a new folder
    // invalidates the cache (kotlin.io.walk would not be).
    androidResources {
        val localeDir = Regex("""values-([a-z]{2,3}(?:-r[A-Z]{2})?|b\+[A-Za-z0-9+]+)""")
        val shipped = file("src/main/res").listFiles().orEmpty()
            .filter { it.isDirectory && File(it, "strings.xml").isFile }
            .mapNotNull { localeDir.matchEntire(it.name)?.groupValues?.get(1) }
        val modernAliases = mapOf("in" to "id", "iw" to "he")
        localeFilters += (listOf("en", "pt") + shipped + shipped.mapNotNull { modernAliases[it] })
            .distinct().sorted()
    }
    buildToolsVersion = "37.0.0"
    ndkVersion = "30.0.14904198"

    // Instrumented tests (app/src/androidTest) run against the non-minified "instrumented" build
    // type (RemEx-3dvre). Under release they could not launch: R8 had stripped what they call,
    // and the ComponentActivity from ui-test-manifest was never declared.
    // Run them on the emulator, never the daily-driver phone, with its screen awake (a sleeping
    // screen fails every Compose test with "No compose hierarchies found"):
    //   adb -s emulator-5554 shell svc power stayon true
    //   adb -s emulator-5554 shell input keyevent KEYCODE_WAKEUP
    //   ANDROID_SERIAL=emulator-5554 ./gradlew connectedInstrumentedAndroidTest
    //
    // Unit tests still run against RELEASE, which is what ships. AGP 9 only creates unit-test
    // tasks for testBuildType by default, so gradle.properties sets
    // android.onlyEnableUnitTestForTheTestedBuildType=false. Without it `testReleaseUnitTest`
    // does not exist, and `scripts/verify.ps1 -Scope android` once failed on that for weeks
    // with the error swallowed (RemEx-thvf).
    testBuildType = "instrumented"

    testOptions {
        unitTests {
            // Return defaults instead of throwing on unmocked android.* framework calls
            // (e.g. android.util.Log used inside RemexCoreClient's catch blocks). Tests
            // that exercise singletons whose static init touches Log would otherwise fail
            // with "Method e in android.util.Log not mocked". See:
            // https://developer.android.com/r/studio-ui/build/not-mocked
            isReturnDefaultValues = true

            // Hand the repo root to unit tests explicitly rather than letting them guess it from
            // a working directory. PairingErrorCodesCoverageTest reads a C# file two levels up
            // (remex.core/Native/PairingErrorCodes.cs) to prove the Kotlin mapping still covers
            // every native cause; a relative-path guess would break the moment Gradle changed the
            // test working directory, with an error saying nothing about why. (RemEx-odkk.)
            all {
                val repoRoot = rootProject.projectDir.parentFile
                it.systemProperty("remex.repoRoot", repoRoot.absolutePath)

                // The vector generator (GenerateMcuVectorsTest) writes into both repos; it only
                // runs when asked for by name, and this is how the ask reaches the test JVM.
                it.systemProperty(
                        "remex.generateMcuVectors",
                        (project.findProperty("remex.generateMcuVectors") ?: "false").toString()
                )
                // ControlBuildSwitchTest checks the merged manifest against this; remex.mergedManifest
                // is wired per variant in androidComponents below, from the artifact API.
                it.systemProperty("remex.control", remexControlEnabled.toString())
                // verify.ps1's control-off run sets this; as an input, a run that asks for a check is never skipped.
                it.inputs.property(
                        "remexExpectControl",
                        providers.environmentVariable("REMEX_EXPECT_CONTROL").orElse(""),
                )
                // McuVectorsFixtureTest compares the PC copy of the oracle byte for byte; same
                // reasoning as the PairingErrorCodes input below — an edit to only that file must
                // not leave the guard skipped as up-to-date.
                it.inputs
                        .file(File(repoRoot, "remex.core.tests/Fixtures/mcu-vectors.json"))
                        .withPropertyName("mcuVectorsPcCopy")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // NoTelemetrySdkTest reads these as text, which are not test inputs on their own.
                it.inputs
                        .files(
                                File(repoRoot, "remex.android/build.gradle.kts"),
                                File(repoRoot, "remex.android/app/build.gradle.kts"),
                                File(repoRoot, "remex.android/app/src/main/AndroidManifest.xml")
                        )
                        .withPropertyName("telemetryBanBuildFiles")
                        .withPathSensitivity(PathSensitivity.RELATIVE)

                // ControlServiceConfigTest reads the accessibility config as text; an attribute edit
                // changes no class, so without this the test would be skipped as up-to-date.
                it.inputs
                        .file(File(projectDir, "src/main/res/xml/remex_control_service.xml"))
                        .withPropertyName("controlServiceConfig")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)
                // It also reads the service's English description, which Play reviews.
                it.inputs
                        .file(File(projectDir, "src/main/res/values/strings.xml"))
                        .withPropertyName("englishStrings")
                        .withPathSensitivity(PathSensitivity.RELATIVE)

                // Live Handshake splash (RemEx-8g6n0): LiveHandshakeDirectorTest reads the shared
                // director vectors and LiveHandshakeShaderParityTest compares the PC shader byte for
                // byte. Both live outside this module, so an edit to only them must still rerun.
                it.inputs
                        .file(File(repoRoot, "docs/specs/live-handshake-director-vectors.json"))
                        .withPropertyName("liveHandshakeDirectorVectors")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)
                it.inputs
                        .file(File(repoRoot, "remex.branding/Shaders/live_handshake_field.sksl"))
                        .withPropertyName("liveHandshakeFieldShaderPc")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // And declare that C# file as a task INPUT. Without this, Gradle's up-to-date
                // check has no idea the test depends on it, so editing ONLY that file leaves the
                // test skipped as up-to-date — the guard would go quiet in exactly the situation
                // it exists for. Verified: adding an unmapped code and re-running reported BUILD
                // SUCCESSFUL until this line existed, and only --rerun-tasks revealed the failure.
                it.inputs
                        .file(File(repoRoot, "remex.core/Native/PairingErrorCodes.cs"))
                        .withPropertyName("pairingErrorCodesSource")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // Same reasoning for the source-scanning guards, which read Kotlin main sources
                // off disk (DeadSdkGuardTest, SendCommandThreadingTest and friends).
                it.inputs
                        .files(fileTree("src/main/java") { include("**/*.kt") })
                        .withPropertyName("scannedKotlinMainSources")
                        .withPathSensitivity(PathSensitivity.RELATIVE)

                // And this build script, because DeadSdkGuardTest parses minSdk out of it rather
                // than hardcoding 34. A minSdk bump is the change that guard has the most to say
                // about — every `>= VANILLA_ICE_CREAM` in the tree becomes dead the moment minSdk
                // reaches 35 — and it is also a change that need not alter a single .class byte,
                // so without this it is precisely the run Gradle would skip. (RemEx-jcl4p.)
                it.inputs
                        .file(File(projectDir, "build.gradle.kts"))
                        .withPropertyName("appBuildScriptForMinSdk")
                        .withPathSensitivity(PathSensitivity.RELATIVE)

                // And for the pairing PHASE tokens, which live in a third C# file. PairingPhaseTest
                // reads AndroidNativeExports.cs to prove every token the native side emits is mapped
                // to a localized sentence here, and that every token it declares is actually emitted.
                // Without this line, renaming a token or deleting an emission changes only C# — so
                // testDebugUnitTest reports UP-TO-DATE and the guard never runs. (RemEx-g87x.)
                it.inputs
                        .file(File(repoRoot, "remex.core/Native/AndroidNativeExports.cs"))
                        .withPropertyName("pairingPhasesSource")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // Same arrangement for the "end process" failure codes, and for the same reason:
                // ProcessKillErrorCodesCoverageTest reads this file to prove every code the host
                // can send is mapped to a localized string here. (RemEx-r37a.)
                it.inputs
                        .file(File(repoRoot, "remex.core/Models/ProcessKillErrorCodes.cs"))
                        .withPropertyName("processKillErrorCodesSource")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // And for the file-consent DENY reasons. VolumesOutcomeTest reads
                // FileConsentDenyReasons out of this file to prove the phone still matches the token
                // the PC sends, and that no code has been added on the host that this screen would
                // silently render as a plain "declined". (RemEx-3qmd, review.)
                it.inputs
                        .file(File(repoRoot, "remex.core/Models/FileTransferMessages.cs"))
                        .withPropertyName("fileConsentDenyReasonsSource")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                        .optional(true)

                // ScreenNameSubstitutionTests reads these three by text to prove a body that
                // declares %1$s also supplies the argument. strings.xml is the one that NEEDS the
                // declaration: editing a value does not change the R class, so without this a
                // change that deletes a placeholder leaves the test up-to-date and unrun -- the
                // same silent-skip RemEx-odkk documents. The two .kt files recompile anyway, but
                // are declared alongside so the dependency is stated rather than inferred.
                // KeycapAccessibleNameTests reads every locale file, and a translation-only edit
                // changes no R id, so without these the guard sits up-to-date through exactly the
                // change it exists to check (the RemEx-odkk trap, again).
                // Every values*/strings.xml, since all 49 languages are held to that rule now (Play's
                // machine translations are most of them).
                it.inputs
                        .files(fileTree(File(projectDir, "src/main/res")) { include("values*/strings.xml") })
                        .withPropertyName("screenNameSubstitution:localeStrings")
                        .withPathSensitivity(PathSensitivity.RELATIVE)
                listOf(
                                "src/main/java/com/clindsay94/remex/ui/screens/TutorialScreen.kt",
                                "src/main/java/com/clindsay94/remex/ui/screens/FaqScreen.kt",
                        )
                        .forEach { path ->
                            it.inputs
                                    .file(File(projectDir, path))
                                    .withPropertyName("screenNameSubstitution:" + path)
                                    .withPathSensitivity(PathSensitivity.RELATIVE)
                                    .optional(true)
                        }
            }
        }
    }

    sourceSets {
        getByName("main") {
            // Keep packaging deterministic by ignoring src/main/jniLibs for Remex.Core.
            jniLibs.directories.clear()
        }
        getByName("debug") {
            jniLibs.directories.clear()
            jniLibs.directories.add(layout.buildDirectory.dir("generated/remexJniLibs/debug").get().asFile.absolutePath)
        }
        getByName("release") {
            jniLibs.directories.clear()
            jniLibs.directories.add(layout.buildDirectory.dir("generated/remexJniLibs/release").get().asFile.absolutePath)
        }
        // Packages the RELEASE libRemexCore.so, the same native core that ships.
        getByName("instrumented") {
            jniLibs.directories.clear()
            jniLibs.directories.add(layout.buildDirectory.dir("generated/remexJniLibs/release").get().asFile.absolutePath)
        }
    }
    dependenciesInfo {
        includeInApk = true
        includeInBundle = true
    }
}

abstract class RemexMergedManifestArg : CommandLineArgumentProvider {
    @get:InputFile
    @get:PathSensitive(PathSensitivity.NONE)
    abstract val manifest: RegularFileProperty

    override fun asArguments(): Iterable<String> = listOf("-Dremex.mergedManifest=${manifest.get().asFile.absolutePath}")
}

androidComponents {
    onVariants { variant ->
        if (!remexControlEnabled) {
            variant.sources.manifests.addStaticManifestFile("src/controlOff/AndroidManifest.xml")
        }
        // The manifest the APK is packaged from, so ControlBuildSwitchTest checks what ships.
        val mergedManifest = variant.artifacts.get(SingleArtifact.MERGED_MANIFEST)
        val unitTestTask = "test${variant.name.replaceFirstChar { it.uppercase() }}UnitTest"
        val manifestArg = objects.newInstance(RemexMergedManifestArg::class.java).apply { manifest.set(mergedManifest) }
        tasks.withType<Test>().matching { it.name == unitTestTask }.configureEach {
            jvmArgumentProviders.add(manifestArg)
        }

        val mainOutput =
            variant.outputs.single { it.outputType == VariantOutputConfiguration.OutputType.SINGLE }
        val globalVersionName = android.defaultConfig.versionName ?: "1.0"

        // Use set on the file name property directly using the newer variant API
        if (mainOutput is VariantOutputImpl) {
            mainOutput.outputFileName.set("RemEx-V${globalVersionName}-${variant.name}.apk")
        }
    }
}


val remexGeneratedDebugJniRoot =
    layout.buildDirectory.get().asFile.resolve("generated/remexJniLibs/debug")
val remexGeneratedReleaseJniRoot =
    layout.buildDirectory.get().asFile.resolve("generated/remexJniLibs/release")
val androidNdkVersion = "30.0.14904198"
val androidSdkDir = androidLocalProperties.getProperty("sdk.dir")
    ?: error("Missing sdk.dir in local.properties")
val androidNdkDir = File(androidSdkDir, "ndk/$androidNdkVersion")
val androidNdkDirForMsbuild = androidNdkDir.absolutePath.trimEnd('\\', '/') + File.separator

val remexGeneratedDebugArm64So = File(remexGeneratedDebugJniRoot, "arm64-v8a/libRemexCore.so")
val remexGeneratedReleaseArm64So = File(remexGeneratedReleaseJniRoot, "arm64-v8a/libRemexCore.so")
val mergedDebugArm64So = layout.buildDirectory.get().asFile.resolve(
    "intermediates/merged_native_libs/debug/mergeDebugNativeLibs/out/lib/arm64-v8a/libRemexCore.so"
)
val mergedReleaseArm64So = layout.buildDirectory.get().asFile.resolve(
    "intermediates/merged_native_libs/release/mergeReleaseNativeLibs/out/lib/arm64-v8a/libRemexCore.so"
)
val strippedDebugArm64So = layout.buildDirectory.get().asFile.resolve(
    "intermediates/stripped_native_libs/debug/stripDebugDebugSymbols/out/lib/arm64-v8a/libRemexCore.so"
)
val strippedReleaseArm64So = layout.buildDirectory.get().asFile.resolve(
    "intermediates/stripped_native_libs/release/stripReleaseDebugSymbols/out/lib/arm64-v8a/libRemexCore.so"
)

fun ByteArray.toHexString(): String = joinToString("") { "%02x".format(it) }

fun sha256(file: File): String {
    val digest = MessageDigest.getInstance("SHA-256")
    file.inputStream().buffered().use { input ->
        val buffer = ByteArray(8192)
        while (true) {
            val read = input.read(buffer)
            if (read <= 0) {
                break
            }
            digest.update(buffer, 0, read)
        }
    }
    return digest.digest().toHexString()
}

fun sha256(bytes: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(bytes).toHexString()

fun requireExistingFile(file: File, label: String): File {
    if (!file.exists()) {
        throw GradleException("$label not found: ${file.absolutePath}")
    }
    return file
}

fun latestApkIn(directory: File): File {
    val apks = directory
        .listFiles()
        ?.filter { it.isFile && it.extension.equals("apk", ignoreCase = true) }
        ?.sortedByDescending { it.lastModified() }
        .orEmpty()

    return apks.firstOrNull()
        ?: throw GradleException("No APK was found in ${directory.absolutePath}")
}

// Candidate locations for the NativeAOT-built libRemexCore.so, covering BOTH the legacy
// per-project bin/ layout and the repo-wide artifacts/ layout (Directory.Build.props sets
// UseArtifactsOutput=true, which relocates output to
// artifacts/bin/remex.core/<config-lower>_net10.0-android_android-arm64/native/).
// remexCoreProjectDir is <repoRoot>/remex.core, so its parent is the repo root.
fun arm64PublishedSoCandidates(remexCoreProjectDir: File, configuration: String): List<File> {
    val repoRoot = remexCoreProjectDir.parentFile
    val artifactsPivot = "${configuration.lowercase()}_net10.0-android_android-arm64"
    return listOf(
        // Artifacts layout (current default) — native lib and publish output.
        File(repoRoot, "artifacts/bin/remex.core/$artifactsPivot/native/libRemexCore.so"),
        File(repoRoot, "artifacts/publish/remex.core/$artifactsPivot/libRemexCore.so"),
        // Legacy per-project layout (UseArtifactsOutput disabled).
        File(remexCoreProjectDir, "bin/$configuration/net10.0-android/android-arm64/native/libRemexCore.so"),
        File(remexCoreProjectDir, "bin/$configuration/net10.0-android/android-arm64/publish/libRemexCore.so")
    )
}

fun getArm64PublishedSoPath(remexCoreProjectDir: File, configuration: String): File {
    val candidates = arm64PublishedSoCandidates(remexCoreProjectDir, configuration)
    return candidates
        .filter { it.exists() }
        .maxByOrNull { it.lastModified() }
        ?: candidates.first()
}

val javaSdkDirTopLevel: String? = project.findProperty("org.gradle.java.home")?.toString() ?: System.getProperty("java.home")

// The .NET toolchain identity, as task inputs for the two publish tasks below. `dotnet --version` is
// the SDK (and with it the ILCompiler pack), `dotnet workload --version` the Android workload set.
// Either changing must rebuild the .so even when no source did. Lazy: resolved only when a publish
// task is in the graph (~0.25 s together, measured), never at configuration time.
val dotnetSdkVersion = providers.exec { commandLine("dotnet", "--version") }
    .standardOutput.asText.map { it.trim() }
val dotnetWorkloadVersion = providers.exec { commandLine("dotnet", "workload", "--version") }
    .standardOutput.asText.map { it.trim() }

// Declares what libRemexCore.so is a function of, so Gradle skips the dotnet invocation when nothing
// changed (perf audit P4-7). Without inputs and outputs the Exec task ran on every Android build:
// ~2 s of restore and MSBuild evaluation per build even when MSBuild then found nothing to do.
//
// THE FAILURE THIS MUST NEVER HAVE IS A STALE .so. A source edit Gradle does not see ships the old
// library with no error anywhere - SyncRemexCoreSoTask's ELF check (REGRESSION-GUARDS) cannot tell
// old from new. So the inputs are deliberately wider than the compile: the WHOLE remex.core tree
// (every .cs incl. Native/AndroidNativeExports.cs - the JNI entry points - plus the csproj and its
// Directory.Build.targets), the repo-root MSBuild props that reach every project (package versions,
// warnings-as-errors, the NativeAOT settings), build/ which those props import, the exact command
// line, and the toolchain versions above. remex.core has no ProjectReference, so nothing outside
// these reaches the .so. The outputs are every candidate path the sync task reads, so deleting or
// rewriting the .so (a manual dotnet build, a clean) also makes the task run again.
// Escape hatch if this is ever doubted: `gradlew --rerun-tasks` or delete artifacts/bin/remex.core.
fun Exec.declareRemexCoreBuildInputs(configuration: String) {
    inputs.files(fileTree(remexCoreProjectDirLocal) { exclude("bin/**", "obj/**") })
        .withPropertyName("remexCoreSources")
        .withPathSensitivity(PathSensitivity.RELATIVE)
    inputs.files(
        File(repoRootDir, "Directory.Build.props"),
        File(repoRootDir, "Directory.Packages.props"),
        fileTree(File(repoRootDir, "build"))
    )
        .withPropertyName("repoMsbuildProps")
        .withPathSensitivity(PathSensitivity.RELATIVE)
        .optional(true)
    inputs.property("commandLine", commandLine.joinToString("\n"))
    inputs.property("dotnetSdkVersion", dotnetSdkVersion)
    inputs.property("dotnetWorkloadVersion", dotnetWorkloadVersion)
    outputs.files(arm64PublishedSoCandidates(remexCoreProjectDirLocal, configuration))
        .withPropertyName("libRemexCoreSo")
}

val publishRemexCoreAndroidDebug by project.tasks.registering(Exec::class) {
    group = "remex"
    description = "Builds and links Remex.Core Android arm64 debug native library"
    workingDir = repoRootDir
    commandLine(
        "dotnet",
        "msbuild",
        "remex.core/remex.core.csproj",
        "-restore",
        "-t:Build,LinkNative",
        "-p:Configuration=Debug",
        "-p:TargetFramework=net10.0-android",
        "-p:RuntimeIdentifier=android-arm64",
        "-p:AndroidSdkDirectory=$androidSdkDir",
        "-p:AndroidNdkDirectory=$androidNdkDirForMsbuild",
        "-p:JavaSdkDirectory=$javaSdkDirTopLevel"
    )
    declareRemexCoreBuildInputs("Debug")
}

val publishRemexCoreAndroidRelease by project.tasks.registering(Exec::class) {
    group = "remex"
    description = "Builds and links Remex.Core Android arm64 release native library"
    workingDir = repoRootDir
    commandLine(
        "dotnet",
        "msbuild",
        "remex.core/remex.core.csproj",
        "-restore",
        "-t:Build,LinkNative",
        "-p:Configuration=Release",
        "-p:TargetFramework=net10.0-android",
        "-p:RuntimeIdentifier=android-arm64",
        "-p:AndroidSdkDirectory=$androidSdkDir",
        "-p:AndroidNdkDirectory=$androidNdkDirForMsbuild",
        "-p:JavaSdkDirectory=$javaSdkDirTopLevel"
    )
    declareRemexCoreBuildInputs("Release")
}


abstract class SyncRemexCoreSoTask : DefaultTask() {
    @get:Input
    abstract val configuration: Property<String>

    @get:Input
    abstract val rcDir: Property<String>

    // The dotnet-published source .so candidates, declared as CONTENT-tracked inputs. Without this,
    // gradle only sees the (unchanging) configuration/rcDir strings and keeps the task UP-TO-DATE on an
    // -NoClean build even when the published library changed — so the APK packaged a stale .so and the
    // downstream hash verification failed (RemEx-l79). PathSensitivity.NONE: only content matters, not
    // which candidate path supplied it. Missing candidates are treated as empty by gradle.
    @get:InputFiles
    @get:PathSensitive(PathSensitivity.NONE)
    abstract val sourceCandidates: ConfigurableFileCollection

    @get:OutputFile
    abstract val generatedSo: RegularFileProperty

    @TaskAction
    fun doSync() {
        val conf = configuration.get()
        val generated = generatedSo.get().asFile

        // Read the candidate .so paths straight from the declared task inputs, so the up-to-date check
        // and the actual copy can never diverge (RemEx-l79). This MUST read the task property rather
        // than call the script-level arm64PublishedSoCandidates(): referencing a build-script function
        // from inside the task class captures the script instance and makes Gradle reject the class as
        // a non-static inner class. The registration populates sourceCandidates from that same helper.
        val candidates = sourceCandidates.files.toList()

        // Verify a file is a 64-bit AArch64 ELF so a stale/corrupt/cross-config artifact can never be
        // packaged into the APK (RemEx-hht). ELF header: magic 0x7F454C46, EI_CLASS==2 (64-bit) at
        // offset 4, e_machine==0xB7 (EM_AARCH64) little-endian u16 at offset 18.
        fun isAarch64Elf(file: File): Boolean = try {
            file.inputStream().use { input ->
                val header = ByteArray(20)
                if (input.read(header) < header.size) {
                    false
                } else {
                    val magicOk = header[0] == 0x7F.toByte() && header[1] == 'E'.code.toByte() &&
                        header[2] == 'L'.code.toByte() && header[3] == 'F'.code.toByte()
                    val is64Bit = header[4].toInt() == 2
                    val machine = (header[18].toInt() and 0xFF) or ((header[19].toInt() and 0xFF) shl 8)
                    magicOk && is64Bit && machine == 0xB7
                }
            }
        } catch (e: Exception) {
            false
        }

        // Restrict candidates to the requested configuration before choosing the newest. artifactsPivot
        // lowercases conf while bin/$conf preserves case, so the substring match must be case-insensitive
        // (RemEx-hht) — otherwise a "Release" request could match a path the casing comparison missed.
        val confLower = conf.lowercase()
        val source = candidates
            .filter { it.exists() }
            .filter { it.absolutePath.lowercase().contains(confLower) }
            .maxByOrNull { it.lastModified() }
            ?: candidates.first()

        if (!source.exists()) {
            throw GradleException("Published $conf libRemexCore.so not found: ${source.absolutePath}")
        }

        if (!isAarch64Elf(source)) {
            throw GradleException(
                "$conf libRemexCore.so at ${source.absolutePath} is not a 64-bit AArch64 ELF " +
                    "(stale, corrupt, or cross-config build). Rebuild Remex.Core for android-arm64."
            )
        }

        generated.parentFile.mkdirs()
        source.copyTo(generated, overwrite = true)

        fun sha256local(file: File): String {
            val digest = MessageDigest.getInstance("SHA-256")
            file.inputStream().buffered().use { input ->
                val buffer = ByteArray(8192)
                while (true) {
                    val read = input.read(buffer)
                    if (read <= 0) {
                        break
                    }
                    digest.update(buffer, 0, read)
                }
            }
            return digest.digest().joinToString("") { "%02x".format(it) }
        }

        val sourceHash = sha256local(source)
        val destHash = sha256local(generated)
        if (sourceHash != destHash) {
            throw GradleException(
                "$conf native library hash mismatch after sync. source=$sourceHash, destination=$destHash"
            )
        }
        if (generated.lastModified() < source.lastModified()) {
            throw GradleException(
                "$conf generated libRemexCore.so is older than published source. source=${source.lastModified()}, destination=${generated.lastModified()}"
            )
        }

        println("Synced $conf libRemexCore.so => ${generated.absolutePath} (sha256=$destHash)")
    }
}

val syncRemexCoreDebugSo by project.tasks.registering(SyncRemexCoreSoTask::class) {
    group = "remex"
    description = "Publishes and synchronizes debug libRemexCore.so into generated jniLibs"
    dependsOn(publishRemexCoreAndroidDebug)

    configuration.set("Debug")
    rcDir.set(remexCoreProjectDirLocal.absolutePath)
    sourceCandidates.from(arm64PublishedSoCandidates(remexCoreProjectDirLocal, "Debug"))
    generatedSo.set(remexGeneratedDebugArm64So)
}

val syncRemexCoreReleaseSo by project.tasks.registering(SyncRemexCoreSoTask::class) {
    group = "remex"
    description = "Publishes and synchronizes release libRemexCore.so into generated jniLibs"
    dependsOn(publishRemexCoreAndroidRelease)

    configuration.set("Release")
    rcDir.set(remexCoreProjectDirLocal.absolutePath)
    sourceCandidates.from(arm64PublishedSoCandidates(remexCoreProjectDirLocal, "Release"))
    generatedSo.set(remexGeneratedReleaseArm64So)
}

abstract class VerifyRemexCoreInApkTask : DefaultTask() {
    @get:Input
    abstract val configuration: Property<String>

    @get:Input
    abstract val rcDir: Property<String>

    // Not @InputFile: both files are produced by upstream tasks (syncRemexCore*So and
    // mergeXNativeLibs) and do not exist yet at task-property-validation time on a fresh/clean
    // build. With the configuration cache enabled, declaring them @InputFile makes Gradle fail
    // validation ("input file ... doesn't exist") before the producing task runs — this is what
    // broke `remexFreshAssembleDebug` until the config cache was cleared by hand. Same rationale
    // as strippedArm64So/apkDirectory below: the task has no outputs (so it always reruns) and
    // verifies existence + content hashes at execution time, so a formal input adds nothing.
    @get:Internal
    abstract val generatedArm64So: RegularFileProperty

    @get:Internal
    abstract val mergedArm64So: RegularFileProperty

    @get:Internal
    abstract val strippedArm64So: RegularFileProperty

    // Not an @InputDirectory: this directory is produced by the assembleDebug/assembleRelease
    // dependency and does not exist yet at task-property-validation time on a fresh/clean build.
    // Declaring it @InputDirectory makes Gradle fail validation ("directory ... doesn't exist")
    // before the producing task runs. The task has no outputs (so it always reruns) and validates
    // the actual APK at execution via latestApkIn(), so tracking it as a formal input adds nothing.
    @get:Internal
    abstract val apkDirectory: DirectoryProperty

    @TaskAction
    fun verify() {
        val conf = configuration.get()
        val rcDirFile = File(rcDir.get())
        val generated = generatedArm64So.get().asFile
        val merged = mergedArm64So.get().asFile
        val stripped = strippedArm64So.asFile.orNull
        val apkDir = apkDirectory.get().asFile

        // Search both the legacy per-project bin/ layout and the repo-wide artifacts/ layout
        // (Directory.Build.props sets UseArtifactsOutput=true). rcDirFile is <repoRoot>/remex.core.
        val repoRoot = rcDirFile.parentFile
        val artifactsPivot = "${conf.lowercase()}_net10.0-android_android-arm64"
        val candidates = listOf(
            File(repoRoot, "artifacts/bin/remex.core/$artifactsPivot/native/libRemexCore.so"),
            File(repoRoot, "artifacts/publish/remex.core/$artifactsPivot/libRemexCore.so"),
            File(rcDirFile, "bin/$conf/net10.0-android/android-arm64/native/libRemexCore.so"),
            File(rcDirFile, "bin/$conf/net10.0-android/android-arm64/publish/libRemexCore.so")
        )

        val published = candidates
            .filter { it.exists() }
            .maxByOrNull { it.lastModified() }
            ?: candidates.first()

        if (!published.exists()) {
            throw GradleException("Published $conf libRemexCore.so not found: ${published.absolutePath}")
        }

        if (!generated.exists()) {
            throw GradleException("Generated $conf libRemexCore.so not found: ${generated.absolutePath}")
        }

        if (!merged.exists()) {
            throw GradleException("Merged $conf libRemexCore.so not found: ${merged.absolutePath}")
        }

        val apks = apkDir
            .listFiles()
            ?.filter { it.isFile && it.extension.equals("apk", ignoreCase = true) }
            ?.sortedByDescending { it.lastModified() }
            .orEmpty()

        val apk = apks.firstOrNull()
            ?: throw GradleException("No APK was found in ${apkDir.absolutePath}")

        fun sha256local(file: File): String {
            val digest = MessageDigest.getInstance("SHA-256")
            file.inputStream().buffered().use { input ->
                val buffer = ByteArray(8192)
                while (true) {
                    val read = input.read(buffer)
                    if (read <= 0) {
                        break
                    }
                    digest.update(buffer, 0, read)
                }
            }
            return digest.digest().joinToString("") { "%02x".format(it) }
        }

        fun sha256localBytes(bytes: ByteArray): String {
            return MessageDigest.getInstance("SHA-256").digest(bytes)
                .joinToString("") { "%02x".format(it) }
        }

        val publishedHash = sha256local(published)
        val generatedHash = sha256local(generated)
        val mergedHash = sha256local(merged)
        val packagedReference = if (stripped != null && stripped.exists()) stripped else merged
        val packagedReferenceHash = sha256local(packagedReference)

        if (publishedHash != generatedHash) {
            throw GradleException(
                "Generated $conf libRemexCore.so is stale. published=$publishedHash, generated=$generatedHash"
            )
        }
        if (publishedHash != mergedHash) {
            throw GradleException(
                "Merged $conf libRemexCore.so is stale. published=$publishedHash, merged=$mergedHash"
            )
        }

        val apkHash = ZipFile(apk).use { zip ->
            val entry = zip.getEntry("lib/arm64-v8a/libRemexCore.so")
                ?: throw GradleException("${apk.name} does not contain lib/arm64-v8a/libRemexCore.so")
            zip.getInputStream(entry).use { input ->
                sha256localBytes(input.readBytes())
            }
        }

        if (apkHash != packagedReferenceHash) {
            throw GradleException(
                "$conf APK contains stale libRemexCore.so. packagedReference=$packagedReferenceHash, apk=$apkHash"
            )
        }
        if (apk.lastModified() < packagedReference.lastModified()) {
            throw GradleException(
                "$conf APK timestamp is older than packaged libRemexCore.so. apk=${apk.lastModified()}, packaged=${packagedReference.lastModified()}"
            )
        }

        println(
            "Verified $conf APK ${apk.name} with libRemexCore.so hash $publishedHash"
        )
    }
}

val verifyRemexCoreInDebugApk by project.tasks.registering(VerifyRemexCoreInApkTask::class) {
    group = "remex"
    description = "Verifies debug APK contains the latest libRemexCore.so built from Remex.Core"
    dependsOn("assembleDebug")
    configuration.set("Debug")
    rcDir.set(remexCoreProjectDirLocal.absolutePath)
    generatedArm64So.set(remexGeneratedDebugArm64So)
    mergedArm64So.set(mergedDebugArm64So)
    strippedArm64So.set(strippedDebugArm64So)
    apkDirectory.set(layout.buildDirectory.dir("outputs/apk/debug"))
}

val verifyRemexCoreInReleaseApk by project.tasks.registering(VerifyRemexCoreInApkTask::class) {
    group = "remex"
    description = "Verifies release APK contains the latest libRemexCore.so built from Remex.Core"
    dependsOn("assembleRelease")
    configuration.set("Release")
    rcDir.set(remexCoreProjectDirLocal.absolutePath)
    generatedArm64So.set(remexGeneratedReleaseArm64So)
    mergedArm64So.set(mergedReleaseArm64So)
    strippedArm64So.set(strippedReleaseArm64So)
    apkDirectory.set(layout.buildDirectory.dir("outputs/apk/release"))
}


val remexFreshAssembleDebug by project.tasks.registering {
    group = "remex"
    description =
        "Hard reset build for debug: clean Android build, assemble, and verify native freshness"
    dependsOn("clean")
    dependsOn("assembleDebug")
    dependsOn(verifyRemexCoreInDebugApk)
}

val remexFreshInstallDebug by project.tasks.registering {
    group = "remex"
    description = "Hard reset build for debug and install APK on a connected device"
    dependsOn(remexFreshAssembleDebug)
    dependsOn("remexUninstallExistingDebugApp")
    dependsOn("installDebug")
}

val remexFreshAssembleRelease by project.tasks.registering {
    group = "remex"
    description =
        "Hard reset build for release: clean Android build, assemble, bundle, and verify native freshness"
    dependsOn("clean")
    dependsOn("assembleRelease")
    dependsOn("bundleRelease")
    dependsOn(verifyRemexCoreInReleaseApk)
}

val remexPublishRelease by project.tasks.registering {
    group = "remex"
    description =
        "Bump version (versionCode+1, patch+1), clean build release APK + AAB, and verify"
    dependsOn("clean")
    dependsOn("mergeReleaseAssets") // Force assets to be merged first
    dependsOn("assembleRelease")
    dependsOn("bundleRelease")
    dependsOn(verifyRemexCoreInReleaseApk)

    // Capture variables to be compatible with configuration cache
    val buildDirFile = layout.buildDirectory.get().asFile
    val currentVersionName = remexVersionName
    val currentVersionCode = remexVersionCode

    doLast {
        val apkDir = buildDirFile.resolve("outputs/apk/release")
        val aabDir = buildDirFile.resolve("outputs/bundle/release")
        val apk = apkDir.listFiles()
            ?.filter { it.extension.equals("apk", ignoreCase = true) }
            ?.maxByOrNull { it.lastModified() }
        val aab = aabDir.listFiles()
            ?.filter { it.extension.equals("aab", ignoreCase = true) }
            ?.maxByOrNull { it.lastModified() }

        println()
        println("═══════════════════════════════════════════════════════")
        println("  RemEx v$currentVersionName (versionCode=$currentVersionCode)")
        println("───────────────────────────────────────────────────────")
        if (apk != null) println("  APK: ${apk.absolutePath}")
        if (aab != null) println("  AAB: ${aab.absolutePath}")
        println("───────────────────────────────────────────────────────")
        println("  Upload the AAB to Google Play Console.")
        println("  version.properties has been updated — commit the change.")
        println("═══════════════════════════════════════════════════════")
    }
}

// Force EVERY task (except clean itself) to run after clean whenever clean is part of the build.
// The remexFreshAssemble* tasks declare dependsOn("clean") + dependsOn("assemble..."), but Gradle
// does not order those dependencies relative to each other, and a mustRunAfter("clean") on the
// top-level assemble task does NOT propagate to its hundreds of transitive AGP tasks
// (processDebugMainManifest, generateDebugGlobalSynthetics, the native sync/merge, etc.). Without
// this, clean runs concurrently with those tasks and deletes their inputs/outputs mid-build, which
// produced intermittent failures: vanished navigation.json, R8 "Compilation failed", "Generated
// libRemexCore.so not found", and "clean: Unable to delete directory (a process is still writing)".
// mustRunAfter is a soft ordering — inert when clean is not in the graph, so a plain
// `assembleDebug`/`assembleRelease` (no clean) is unaffected.
tasks.configureEach {
    if (name != "clean") {
        mustRunAfter("clean")
    }
}

tasks.matching { it.name == "installDebug" }.configureEach {
    mustRunAfter(remexFreshAssembleDebug)
    mustRunAfter("remexUninstallExistingDebugApp")
}

verifyRemexCoreInDebugApk.configure {
    mustRunAfter("assembleDebug")
}

verifyRemexCoreInReleaseApk.configure {
    mustRunAfter("assembleRelease")
}

val remexUninstallExistingDebugApp by project.tasks.registering {
    group = "remex"
    description =
        "Uninstalls existing app package from connected device to avoid signature conflicts"

    val sdkDir = androidSdkDir
    doLast {
        val isWindows = System.getProperty("os.name").contains("Windows", ignoreCase = true)
        val adbExecutable = if (isWindows) {
            File(sdkDir, "platform-tools/adb.exe")
        } else {
            File(sdkDir, "platform-tools/adb")
        }

        if (!adbExecutable.exists()) {
            throw GradleException("adb was not found at ${adbExecutable.absolutePath}")
        }

        val output = StringBuilder()
        val process = ProcessBuilder(
            adbExecutable.absolutePath,
            "uninstall",
            remexAndroidApplicationId
        )
            .redirectErrorStream(true)
            .start()

        process.inputStream.bufferedReader().use { reader ->
            reader.lineSequence().forEach { line ->
                output.appendLine(line)
                if (line.isNotBlank()) {
                    println(line)
                }
            }
        }

        process.waitFor(30, TimeUnit.SECONDS)
        // Give system monitors (like Samsung's npumanager) time to settle after uninstall
        // to avoid transient NameNotFoundException during rapid reinstall.
        Thread.sleep(1000)

        val exitCode = process.exitValue()
        val outputText = output.toString()
        val noDevice = outputText.contains("no devices/emulators found", ignoreCase = true)
        val unknownPackage = outputText.contains("Unknown package", ignoreCase = true)

        if (exitCode != 0 && !unknownPackage && !noDevice) {
            throw GradleException(
                "adb uninstall failed for $remexAndroidApplicationId with exit code $exitCode. Output: $outputText"
            )
        }
    }
}

remexUninstallExistingDebugApp.configure {
    mustRunAfter(remexFreshAssembleDebug)
}

tasks.matching { it.name == "mergeDebugNativeLibs" }.configureEach {
    dependsOn(syncRemexCoreDebugSo)
}

tasks.matching { it.name == "mergeDebugJniLibFolders" }.configureEach {
    dependsOn(syncRemexCoreDebugSo)
}

tasks.matching { it.name == "mergeReleaseNativeLibs" }.configureEach {
    dependsOn(syncRemexCoreReleaseSo)
}

tasks.matching { it.name == "mergeReleaseJniLibFolders" }.configureEach {
    dependsOn(syncRemexCoreReleaseSo)
}

tasks.matching { it.name == "mergeInstrumentedNativeLibs" || it.name == "mergeInstrumentedJniLibFolders" }.configureEach {
    dependsOn(syncRemexCoreReleaseSo)
}

// Connor's decision (RemEx-6cci2): no analytics or crash-reporting SDK, so the Play data safety
// form's "No data collected" stays true. Crashes come from Play's Android vitals instead. Firebase
// has been re-added more than once, so any build that pulls it in, even transitively, fails here.
val bannedTelemetryPlugins = listOf("com.google.gms.google-services", "com.google.firebase.crashlytics", "com.google.firebase.firebase-perf")
bannedTelemetryPlugins.forEach { id ->
    pluginManager.withPlugin(id) {
        throw GradleException("Plugin $id is banned: RemEx ships no analytics or crash SDK (RemEx-6cci2). See docs/ANDROID_SETUP.md.")
    }
}
configurations.configureEach {
    resolutionStrategy.eachDependency {
        val group = requested.group
        val name = requested.name
        val banned =
            (group == "com.google.firebase" &&
                listOf("firebase-analytics", "firebase-crashlytics", "firebase-perf", "firebase-sessions").any(name::startsWith)) ||
                (group == "com.google.android.gms" &&
                    listOf("play-services-measurement", "play-services-ads-identifier").any(name::startsWith))
        if (banned) {
            throw GradleException("$group:$name is banned: RemEx ships no analytics or crash SDK (RemEx-6cci2). See docs/ANDROID_SETUP.md.")
        }
    }
}

dependencies {
    implementation(libs.androidx.documentfile)
    implementation(libs.material)
    implementation(libs.androidx.compose.ui.text.google.fonts)
    implementation(libs.androidx.graphics.path)
    implementation(libs.androidx.graphics.shapes)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.core.splashscreen)
    implementation(libs.tink.android)
    implementation(libs.okhttp)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    // ProcessLifecycleOwner: app-level foreground/background for the telemetry pause (perf audit
    // P0-5). Already on the classpath transitively at this version; declared because we now use it.
    implementation(libs.androidx.lifecycle.process)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.compose.material3.adaptive.navigation.suite)
    implementation(libs.androidx.compose.material3.adaptive)
    implementation(libs.androidx.compose.material3.adaptive.layout)
    implementation(libs.androidx.compose.material3.adaptive.navigation)
    implementation(libs.androidx.compose.material.icons.extended)
    implementation(libs.androidx.navigation.compose)
    // The typed routes in ui/navigation reference @Serializable directly, so the runtime is a
    // direct dependency rather than a ride on navigation-compose's transitive (RemEx-mt43).
    implementation(libs.kotlinx.serialization.core)
    implementation(libs.androidx.datastore.preferences)
    implementation(libs.androidx.work.runtime.ktx)
    implementation(libs.androidx.glance.appwidget)
    implementation(libs.androidx.glance.material3)
    implementation(libs.mlkit.barcode.scanning)
    implementation(libs.androidx.camera.camera2)
    implementation(libs.androidx.camera.lifecycle)
    implementation(libs.androidx.camera.view)
    testImplementation(libs.junit)
    testImplementation("org.mockito:mockito-core:5.23.0")
    testImplementation("org.mockito.kotlin:mockito-kotlin:6.3.0")
    // org.json is an Android stub in unit tests; use the real implementation
    testImplementation("org.json:json:20260522")
    // runTest/StandardTestDispatcher for ThemeSyncSenderTest (RemEx-y06a0.1). Pinned to the
    // kotlinx-coroutines-core version this project actually resolves transitively (checked via
    // `:app:dependencies --configuration releaseRuntimeClasspath`) rather than left to whatever a
    // future transitive bump picks, since coroutines-test asserts its version matches core's.
    testImplementation("org.jetbrains.kotlinx:kotlinx-coroutines-test:1.9.0")
    androidTestImplementation(libs.androidx.junit)
    androidTestImplementation(libs.androidx.espresso.core)
    androidTestImplementation(libs.androidx.compose.ui.test.junit4)
    // ui-tooling must be implementation (not debugImplementation) for Preview classloading in this
    // environment: the workflow is release-only, and debugImplementation drops it from the release
    // classpath the Preview pane renders against. Its exported PreviewActivity is stripped from the
    // RELEASE manifest instead (src/release/AndroidManifest.xml, perf audit P3-29), which lets R8
    // drop the tooling classes from the shipped APK while static Preview keeps working.
    implementation(libs.androidx.compose.ui.tooling)
    // Declares the ComponentActivity that createAndroidComposeRule launches. It has to be in the
    // app under test, and only the instrumented build may carry it (RemEx-3dvre).
    "instrumentedImplementation"(libs.androidx.compose.ui.test.manifest)
}
