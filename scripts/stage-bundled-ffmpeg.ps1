#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Puts the pinned LGPL FFmpeg beside a Windows publish of Remex.Agent, so the installer ships it.

.DESCRIPTION
    The phone window decodes the phone's screen with ffmpeg.exe (RemEx-lycq5.5). This script:
      1. Downloads the FFmpeg build pinned in installer/ffmpeg-bundle.psd1 into a cache under
         artifacts/ (skipped when the cached copy is already there and still matches).
      2. Refuses the file unless its SHA-256 matches the pin.
      3. Copies ffmpeg.exe next to Remex.Agent.exe and puts its licence and notice in licenses\.

    build-remex.ps1, installer/build-installer.ps1 and scripts/update-local-install.ps1 all call it after
    publishing. Runs under Windows PowerShell 5.1 and under pwsh on Windows or Linux.

.PARAMETER PublishDir
    The win-x64 publish folder, e.g. artifacts/publish/remex.agent/release_win-x64.

.PARAMETER CacheDir
    Where the downloaded zip is kept between builds. Defaults to artifacts/ffmpeg-cache.
#>
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$CacheDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
# Windows PowerShell's progress bar slows a large download down by an order of magnitude.
$ProgressPreference = "SilentlyContinue"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$pinPath = Join-Path (Join-Path $RepoRoot "installer") "ffmpeg-bundle.psd1"
$gplPath = Join-Path (Join-Path (Join-Path $RepoRoot "installer") "licenses") "GPL-3.0.txt"
if ([string]::IsNullOrWhiteSpace($CacheDir)) {
    $CacheDir = Join-Path (Join-Path $RepoRoot "artifacts") "ffmpeg-cache"
}

$pin = Import-PowerShellDataFile $pinPath
$expected = $pin.Sha256.ToLowerInvariant()
$zipName = ($pin.Url -split '/')[-1]
$zipPath = Join-Path $CacheDir $zipName

function Get-Sha256([string]$Path) {
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

if (-not (Test-Path $PublishDir)) {
    throw "The publish folder '$PublishDir' does not exist. Publish Remex.Agent for win-x64 first, then run this again."
}
New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null

if ((Test-Path $zipPath) -and (Get-Sha256 $zipPath) -ne $expected) {
    Write-Host "The cached FFmpeg download is damaged or out of date; downloading it again." -ForegroundColor Yellow
    Remove-Item $zipPath -Force
}

if (-not (Test-Path $zipPath)) {
    Write-Host "Downloading FFmpeg $($pin.Version) (LGPL). This happens once per machine and can take a few minutes..." -ForegroundColor DarkCyan
    Write-Host "  $($pin.Url)" -ForegroundColor DarkGray
    $partPath = "$zipPath.part"
    if (Test-Path $partPath) { Remove-Item $partPath -Force }
    if ($PSVersionTable.PSEdition -ne "Core") {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    }
    try {
        Invoke-WebRequest -Uri $pin.Url -OutFile $partPath -UseBasicParsing
    } catch {
        if (Test-Path $partPath) { Remove-Item $partPath -Force }
        throw "Could not download FFmpeg from $($pin.Url): $($_.Exception.Message). Check your internet connection and run the build again."
    }

    $actual = Get-Sha256 $partPath
    if ($actual -ne $expected) {
        Remove-Item $partPath -Force
        throw ("The FFmpeg download does not match the pinned checksum, so it was deleted and not used.`n" +
            "  Expected SHA-256: $expected`n" +
            "  Downloaded file:  $actual`n" +
            "Nothing was added to the build. If you changed installer/ffmpeg-bundle.psd1 on purpose, put the new file's SHA-256 there. " +
            "Otherwise something between you and GitHub altered the file: try again on another network.")
    }
    Move-Item $partPath $zipPath -Force
    Write-Host "FFmpeg download verified (SHA-256 $expected)." -ForegroundColor Green
} else {
    Write-Host "Using the cached FFmpeg $($pin.Version) (SHA-256 verified)." -ForegroundColor DarkGray
}

# Only the two entries needed come out of the zip, written to fixed names, so no entry path is trusted.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$licensesDir = Join-Path $PublishDir "licenses"
New-Item -ItemType Directory -Force -Path $licensesDir | Out-Null
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $wanted = @(
        @{ Suffix = "/bin/ffmpeg.exe"; Target = (Join-Path $PublishDir "ffmpeg.exe") },
        @{ Suffix = "/LICENSE.txt";    Target = (Join-Path $licensesDir "FFmpeg-LICENSE.txt") }
    )
    foreach ($item in $wanted) {
        $entries = @($zip.Entries | Where-Object { $_.FullName.EndsWith($item.Suffix, [StringComparison]::Ordinal) -and ($_.FullName.Split('/').Count -eq $item.Suffix.Split('/').Count) })
        if ($entries.Count -ne 1) {
            throw "The FFmpeg zip has $($entries.Count) entries ending in '$($item.Suffix)' (expected 1). The pinned build's layout changed; check installer/ffmpeg-bundle.psd1."
        }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $item.Target, $true)
    }
} finally {
    $zip.Dispose()
}

Copy-Item $gplPath (Join-Path $licensesDir "GPL-3.0.txt") -Force

$notice = @"
FFmpeg in RemEx
===============

RemEx for Windows includes ffmpeg.exe, an unmodified build of FFmpeg (https://ffmpeg.org).
RemEx runs it as a separate program to show your phone's screen on this PC.

Version:  FFmpeg $($pin.Version) (the $($pin.Branch) release branch, commit $($pin.Commit))
Build:    $zipName
          from FFmpeg-Builds (formerly BtbN/FFmpeg-Builds), release $($pin.ReleaseTag)
          $($pin.ReleaseUrl)
SHA-256:  $expected (of the zip above)

Licence
-------
FFmpeg is free software licensed under the $($pin.License). This build was
configured with --enable-version3 and without --enable-gpl or --enable-nonfree.
The licence text is in FFmpeg-LICENSE.txt. The LGPL v3 adds permissions to the
GNU General Public License v3, whose text is in GPL-3.0.txt.

You may replace ffmpeg.exe in the RemEx folder with another build of FFmpeg.

Source code
-----------
The complete source code for this build is available here:
  FFmpeg at the exact commit used:
    $($pin.SourceUrl)
  FFmpeg $($pin.Branch) release source:
    $($pin.TarballUrl)
  The scripts that built it, with every library and version it includes:
    $($pin.BuildScriptsUrl)

FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.
RemEx is not affiliated with or endorsed by the FFmpeg project.
"@
[System.IO.File]::WriteAllText((Join-Path $licensesDir "FFmpeg-NOTICE.txt"), ($notice -replace "`r?`n", "`r`n"), [System.Text.UTF8Encoding]::new($false))

Write-Host "FFmpeg $($pin.Version) staged in $PublishDir (ffmpeg.exe, licenses\FFmpeg-*.txt)." -ForegroundColor Green
