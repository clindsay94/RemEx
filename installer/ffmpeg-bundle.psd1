# The one place the FFmpeg that ships in the Windows installer is pinned (RemEx-lycq5.5, Connor 2026-12-13).
# scripts/stage-bundled-ffmpeg.ps1 downloads Url, refuses it unless its SHA-256 equals Sha256, and writes
# the notice installed beside it from these fields. To move to a newer build, change every field together
# and re-check the LGPL configuration: `ffmpeg -version` must show --enable-version3 and neither
# --enable-gpl nor --enable-nonfree. Pick a month-end autobuild: FFmpeg-Builds keeps those for two years and
# deletes daily builds after 14 days.
@{
    Version     = 'n9.1-7-gb19b76de55'
    Branch      = '9.1'
    Commit      = 'b19b76de5528db185d0887a931957afbb16d3194'
    License     = 'GNU LGPL version 3 or later'
    ReleaseTag  = 'autobuild-2026-11-30-12-45'
    ReleaseUrl  = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-30-12-45'
    Url         = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n9.1-7-gb19b76de55-win64-lgpl-9.1.zip'
    Sha256      = 'b6542fbb6d391bab3c52f77210e2403b3804b90241c3099f8497d8f4ca772536'
    SourceUrl   = 'https://git.ffmpeg.org/gitweb/ffmpeg.git/commit/b19b76de5528db185d0887a931957afbb16d3194'
    TarballUrl  = 'https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz'
    BuildScriptsUrl = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds'
}
