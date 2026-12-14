using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Core.Services.FileTransfer;
using Remex.Core.Validation;

namespace Remex.Agent.Services.FileTransfer;

public sealed class FileTransferService : IFileTransferService, IStagedFilePromoter
{
    private const long MaxUploadBytes = 5_000_000_000L;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ILogger<FileTransferService> _logger;
    private readonly string _configPath;
    private readonly ThumbnailService _thumbnailService;

    // P1-15: revisiting a folder re-requested (and re-encoded) every thumbnail with no cache on
    // either side. Keyed on resolved path + mtime + size (not path alone), so a changed file never
    // serves a stale thumbnail (C15) - a plain path-keyed cache would. Soft-capped and oldest-evicted,
    // mirroring the Android side's MAX_CACHED_THUMBNAILS approach; this is a singleton service shared
    // across every connected client, so the cache is process-lifetime, not per-connection.
    private const int ThumbnailCacheCap = 500;
    private readonly ConcurrentDictionary<ThumbnailCacheKey, (string? Base64, long InsertedAtMs)> _thumbnailCache = new();

    private readonly record struct ThumbnailCacheKey(string Path, long ModifiedUtcTicks, long Size, int MaxDim);

    private sealed record ConfiguredRoot
    {
        public required string RootId { get; init; }
        public required string DisplayName { get; init; }
        public required string AbsolutePath { get; init; }
        public bool IsWritable { get; init; }
        public bool CanRename { get; init; }
        public bool CanMove { get; init; }
        public bool CanDelete { get; init; }
        public bool CanRemoveRoot { get; init; }
    }

    public FileTransferService(ILogger<FileTransferService> logger)
    {
        _logger = logger;
        // Host-only store. Relocated to machine-wide ProgramData on Windows (unchanged elsewhere)
        // so configured shared roots survive a change of signed-in user — originally, the host
        // running as the LocalSystem service.
        var legacyFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Remex");
        var baseFolder = RemexDataPaths.ResolveDirectory(legacyFolder);
        RemexDataPaths.TryMigrateWindowsFile("file_transfer_roots.json");
        _configPath = Path.Combine(baseFolder, "file_transfer_roots.json");
        // Swept once at construction rather than on every read (RemEx-njzcx): the orphan is left by a
        // killed process, so once per process is the cadence that matches, and the read path here is
        // hot. See PairedClientRegistry for why the sweep must not sit behind an existence check.
        RemexDataPaths.SweepStagingOrphans(_configPath);
        _thumbnailService = new ThumbnailService(logger);
    }

    /// <summary>
    /// Test-only seam (visible to <c>Remex.Agent.Tests</c> via <c>InternalsVisibleTo</c>). Points the
    /// roots config at an explicit path so unit tests can drive copy/move/mkdir/search/metadata against a
    /// temp directory without touching the machine-wide ProgramData store. Not used by DI — the default
    /// container only binds public constructors, so this overload is invisible to host bootstrapping.
    /// </summary>
    internal FileTransferService(ILogger<FileTransferService> logger, string configFilePath)
    {
        _logger = logger;
        _configPath = configFilePath;
        // Swept once at construction rather than on every read (RemEx-njzcx): the orphan is left by a
        // killed process, so once per process is the cadence that matches, and the read path here is
        // hot. See PairedClientRegistry for why the sweep must not sit behind an existence check.
        RemexDataPaths.SweepStagingOrphans(_configPath);
        _thumbnailService = new ThumbnailService(logger);
    }

    /// <summary>
    /// Test-only seam: writes the given roots directly to the config file, bypassing default-root creation
    /// (which would otherwise create folders in the real user profile). Each tuple maps to a configured
    /// shared root with the supplied permission flags.
    /// </summary>
    internal void SeedRootsForTests(
        params (string rootId, string displayName, string absolutePath,
                bool isWritable, bool canRename, bool canMove, bool canDelete, bool canRemoveRoot)[] roots)
    {
        var configured = roots
            .Select(r => new ConfiguredRoot
            {
                RootId = r.rootId,
                DisplayName = r.displayName,
                AbsolutePath = Path.GetFullPath(r.absolutePath),
                IsWritable = r.isWritable,
                CanRename = r.canRename,
                CanMove = r.canMove,
                CanDelete = r.canDelete,
                CanRemoveRoot = r.canRemoveRoot,
            })
            .ToList();
        SaveConfiguredRoots(configured);
    }

    public Task<IReadOnlyList<FileSharedRoot>> ListRootsAsync(CancellationToken ct)
        => Task.FromResult(MapToSharedRoots(LoadConfiguredRoots()));

    public Task<IReadOnlyList<FileEntry>> BrowseAsync(string rootId, string relativePath, CancellationToken ct)
    {
        var dir = new DirectoryInfo(ResolvePath(rootId, relativePath));
        if (!dir.Exists)
            throw new DirectoryNotFoundException($"Directory not found in shared root '{rootId}': {relativePath}");
        return Task.FromResult(EnumerateDirectory(dir));
    }

    // Full-device browse of a mounted volume (RemEx-hb1t). The caller (FileTransferHandler) has already
    // verified this client holds a full-browse consent grant and that volumeAbsolutePath is a real
    // enumerated volume; here we enforce path safety only — ResolveWithinRoot collapses '..' and bounds
    // the resolved path within the volume root (plus the restricted-system-path denylist), so the client
    // cannot escape the volume. Listing is read-only; full browse never exposes write/delete.
    public Task<IReadOnlyList<FileEntry>> BrowseVolumeAsync(string volumeAbsolutePath, string relativePath, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        var dir = new DirectoryInfo(resolved);
        if (!dir.Exists)
            throw new DirectoryNotFoundException($"Folder not found: '{relativePath}'.");
        return Task.FromResult(EnumerateDirectory(dir));
    }

    // Write-op parity for full-device browsing (RemEx-hb1t.3): the SAME physical folder must behave the
    // same whether it was reached via its pinned rootId or via a volume browse. SECURITY: the relative
    // path is resolved within the volume FIRST (collapses '..', restricted-path denylist) — raw client
    // input is never prefix-compared. Deepest containing root wins so the most specific permission set
    // applies. Comparison is ordinal-insensitive on Windows, ordinal on Linux (cross-platform parity).
    public Task<(string RootId, string RelativePath)?> TryMapVolumePathToConfiguredRootAsync(
        string volumeAbsolutePath, string relativePath, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var root in LoadConfiguredRoots()
                     .OrderByDescending(r => Path.GetFullPath(r.AbsolutePath).Length))
        {
            var rootPath = Path.GetFullPath(root.AbsolutePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (resolved.Equals(rootPath, comparison))
                return Task.FromResult<(string, string)?>((root.RootId, string.Empty));

            var rootWithSep = rootPath + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(rootWithSep, comparison))
            {
                var rebased = resolved[rootWithSep.Length..].Replace('\\', '/');
                return Task.FromResult<(string, string)?>((root.RootId, rebased));
            }
        }

        return Task.FromResult<(string, string)?>(null);
    }

    // Shared, resilient directory listing. Entries whose metadata can't be read (locked/protected system
    // files, common when browsing a full volume) are skipped rather than failing the whole listing; an
    // unreadable *directory* still surfaces as an error to the caller.
    private static IReadOnlyList<FileEntry> EnumerateDirectory(DirectoryInfo dir)
    {
        var entries = new List<FileEntry>();
        foreach (var fsi in dir.EnumerateFileSystemInfos())
        {
            // A cross-volume promotion lands its bytes in a temp file beside the destination before
            // renaming it into place, so one can legitimately be here for the length of a transfer,
            // and can be left behind for good by a process killed mid-copy. Neither is anything the
            // person browsing this folder from their phone can act on (RemEx-cojhy).
            //
            // Tested with `is not DirectoryInfo` rather than by reading .Attributes: this sits ahead
            // of the try below, whose whole job is to keep one unreadable entry from failing the
            // listing, so it must not be able to throw. It is also the same question the loop body
            // already answers that way.
            if (fsi is not DirectoryInfo && IsSibling(fsi.Name))
            {
                continue;
            }

            try
            {
                entries.Add(new FileEntry
                {
                    Name = fsi.Name,
                    IsDirectory = fsi is DirectoryInfo,
                    SizeBytes = fsi is FileInfo fi ? fi.Length : 0,
                    ModifiedUnixMs = new DateTimeOffset(fsi.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Skip an entry whose metadata is unreadable; listing the rest beats failing the browse.
            }
        }
        entries.Sort(static (a, b) =>
        {
            var byDir = b.IsDirectory.CompareTo(a.IsDirectory);
            return byDir != 0 ? byDir : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return entries;
    }

    public Task<Stream> OpenForReadAsync(string rootId, string relativePath, CancellationToken ct)
        => OpenForReadCore(ResolvePath(rootId, relativePath), rootId, relativePath);

    // Full-device read of a mounted volume (RemEx-39jw). Same consent/genuine-volume contract as
    // BrowseVolumeAsync: the caller (FileTransferHandler) has already verified full-browse consent and that
    // volumeAbsolutePath is a real enumerated volume. Read-only — there is deliberately no OpenVolumeForWriteAsync.
    public Task<Stream> OpenVolumeForReadAsync(string volumeAbsolutePath, string relativePath, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        return OpenForReadCore(resolved, volumeAbsolutePath, relativePath);
    }

    private static Task<Stream> OpenForReadCore(string resolved, string rootDisplay, string relativePath)
    {
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"File not found in shared root '{rootDisplay}': {relativePath}");
        // SEQUENTIALSCAN ON EVERY BULK STREAM IN THIS FILE, AND FOUR OF THEM WERE NEARLY MISSED
        // (RemEx-ygapg). The re-measurement that split this work looked for them under
        // remex.core and found none, because this file lives under remex.agent - so the split
        // recorded that these sites no longer existed, which would have discharged half of the
        // item while arguing against anyone looking again. A transfer walks a file once, start to
        // end, and never seeks back; the hint asks the cache manager to read ahead and to stop
        // retaining pages behind the cursor, so a large transfer does not evict what else the
        // machine had cached. Asynchronous is what useAsync was setting and is still required.
        return Task.FromResult<Stream>(new FileStream(
            resolved, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan));
    }

    public Task<Stream> OpenForWriteAsync(string rootId, string relativePath, long expectedBytes, CancellationToken ct)
        => Task.FromResult<Stream>(new FileStream(
            ResolveForWrite(rootId, relativePath, expectedBytes),
            FileMode.Create, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan));

    /// <summary>
    /// Applies every write-side check and returns the absolute destination path, creating the parent
    /// directory if needed.
    /// </summary>
    /// <remarks>
    /// Extracted so that opening a stream and promoting a staged file cannot drift apart. These four
    /// checks — size cap, root writability, root-escape safety via <c>ResolvePath</c>, and parent
    /// creation — ARE the write authorization for this service, so a second caller that needed a path
    /// rather than a stream had to reuse them rather than reimplement them (RemEx-fq6f).
    /// </remarks>
    private string ResolveForWrite(string rootId, string relativePath, long expectedBytes)
    {
        if (expectedBytes > MaxUploadBytes)
            throw new ArgumentOutOfRangeException(nameof(expectedBytes), $"File too large ({expectedBytes} bytes). Max is {MaxUploadBytes}.");

        var root = GetConfiguredRoot(rootId);
        if (!root.IsWritable)
            throw new UnauthorizedAccessException($"Shared root '{root.DisplayName}' is read-only.");

        var resolved = RefuseRootItself(ResolvePath(rootId, relativePath), root, relativePath);
        var dir = Path.GetDirectoryName(resolved);
        if (dir is not null && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        return resolved;
    }

    public Task PromoteStagedFileAsync(
        string rootId, string relativePath, long expectedBytes, string stagingPath, CancellationToken ct)
        => PromoteStagedFileToPathAsync(stagingPath, ResolveForWrite(rootId, relativePath, expectedBytes), ct);

    /// <summary>
    /// Moves a verified staging file onto an absolute destination path: a rename on the same volume
    /// (with the destination directory's inherited ACL restored), otherwise a copy beside the
    /// destination that is renamed onto it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SPLIT OUT OF <see cref="PromoteStagedFileAsync"/> SO A PC-CHOSEN LOCAL FOLDER GETS THE SAME
    /// LANDING (RemEx-xt0af). A file the PC pulls from a phone stages under the machine-wide staging
    /// directory exactly like a phone push does, so it needs the same two protections: the atomic
    /// replace, and the ACL repair that stops it arriving with ProgramData's permissions. The shared-root
    /// method resolves and authorises its destination first and then calls this; the pull path's
    /// destination is a folder the person at the PC picked, so it has no shared root to resolve.
    /// </para>
    /// <para>
    /// THIS DOES NO AUTHORISATION OF ITS OWN. Every caller must already have decided the destination
    /// is one it may write. Do not wire it to anything a phone can name.
    /// </para>
    /// </remarks>
    public async Task PromoteStagedFileToPathAsync(string stagingPath, string destination, CancellationToken ct)
    {
        // Same volume: a rename. This is the whole point of the bead — the previous code re-read the
        // staged file and streamed it to the destination, so a 5 GB push cost 10 GB of writes plus a
        // 5 GB read to move bytes that were already on the right disk.
        //
        // On this branch it is also SAFER, not just faster, for two separate reasons. First, the copy
        // opened the destination with FileMode.Create, which truncates before the first byte arrives,
        // so a failure midway left the user's pre-existing file destroyed and replaced by a fragment;
        // a true rename replaces atomically. Second, ResolveWithinRoot is purely lexical and does not
        // resolve reparse points, so FileMode.Create would happily write THROUGH a symlink or junction
        // planted in the shared root to a target outside it — MoveFileEx and rename() replace the link
        // itself. (Atomicity is claimed only here: see the fallback below.)
        if (AreSameVolume(stagingPath, destination))
        {
            MoveIntoPlace(stagingPath, destination);
            RestoreInheritedAcl(destination);
            return;
        }

        // Different volume: bytes genuinely have to cross, so stream them. File.Move would fall back to
        // an internal copy here anyway (MOVEFILE_COPY_ALLOWED on Windows, an EXDEV fallback on Unix),
        // but that copy is synchronous, uncancellable and NOT atomic — this keeps the await points and
        // honours ct on a transfer that can legitimately run for minutes.
        //
        // THE BYTES LAND BESIDE THE DESTINATION AND ARE RENAMED ONTO IT — this path must never open
        // the destination itself for write (RemEx-cojhy). It used to, with FileMode.Create, which
        // truncates before the first byte arrives. Uploading a file that already lives in this root
        // makes the destination the very file the client still has open and is reading from, and on
        // any platform where that open succeeds — Linux does — the user's file is destroyed mid-read
        // and replaced with a copy of itself streamed through a socket. Landing via a rename gives
        // this path the same all-or-nothing replace the same-volume branch above already had.
        //
        // The sibling is created in the destination's own directory, so it inherits that directory's
        // ACL and needs no fixup — unlike the rename above, whose file arrives from staging. NOTE
        // that this also means an overwrite RESETS a destination file's own explicit ACL to the
        // directory's inherited one. That is a deliberate change and it makes this branch agree with
        // the same-volume branch, which has always reset it through RestoreInheritedAcl.
        //
        // Any sibling left by a process killed mid-copy is swept the next time this directory is
        // promoted into, and hidden from browse listings meanwhile (see SiblingPattern).
        SweepAbandonedSiblings(Path.GetDirectoryName(destination));

        var sibling = SiblingPathFor(destination);
        var created = false;
        try
        {
            await using (var src = new FileStream(
                stagingPath, FileMode.Open, FileAccess.Read, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var dst = new FileStream(
                sibling, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                await src.CopyToAsync(dst, 65536, ct);
                await dst.FlushAsync(ct);
            }

            MoveIntoPlace(sibling, destination);
        }
        catch
        {
            // A half-written sibling is litter in the user's own folder, so it goes whatever went
            // wrong — including a cancellation part-way through the copy. Guarded on `created` so
            // this only deletes a file this call actually made: CreateNew can also fail with
            // directory-not-found, access-denied, name-too-long or disk-full, and in none of those
            // is there anything of ours on disk to remove.
            if (created) TryDelete(sibling);
            throw;
        }
    }

    /// <summary>Names the temp file a cross-volume promotion lands in before renaming it into place.</summary>
    /// <remarks>
    /// THE STEM IS TRUNCATED TO KEEP THE COMPONENT LEGAL. The suffix adds 43 characters, and nothing
    /// upstream caps a filename's length — <c>FilePathValidation</c> has no length rule — so a legal
    /// 245-character name would produce an illegal 288-character sibling and fail a transfer that
    /// works fine when the root happens to sit on the staging volume. NAME_MAX is 255 on both NTFS
    /// and ext4 regardless of long-path settings.
    /// </remarks>
    internal static string SiblingPathFor(string destination)
    {
        // BYTES, NOT CHARACTERS. ext4 measures a name component in UTF-8 bytes; NTFS measures it in
        // UTF-16 code units. Budgeting on string.Length is therefore right on Windows and wrong on
        // Linux for any non-ASCII name — a 150-character CJK name is ~250 bytes, passes a character
        // budget untouched, and produces a sibling that fails ENAMETOOLONG. Counting bytes is
        // correct on both, because it is never larger than the UTF-16 count for the ASCII case that
        // NTFS is strict about.
        const int nameMaxBytes = 255;

        var directory = Path.GetDirectoryName(destination) ?? string.Empty;
        var suffix = ".remexnew-" + Guid.NewGuid().ToString("N");
        var stem = Path.GetFileName(destination);

        var budget = nameMaxBytes - suffix.Length; // The suffix is ASCII, so bytes == chars for it.
        if (Encoding.UTF8.GetByteCount(stem) > budget)
        {
            stem = TrimToBytes(stem, budget);
        }

        return Path.Combine(directory, stem + suffix);
    }

    /// <summary>Trims <paramref name="text"/> to at most <paramref name="maxBytes"/> of UTF-8.</summary>
    /// <remarks>
    /// Cuts on rune boundaries. Slicing by index instead can split a surrogate pair, and .NET's UTF-8
    /// encoder turns the lone surrogate that leaves behind into U+FFFD — so the name would not merely
    /// be shortened, it would contain a replacement character.
    /// </remarks>
    private static string TrimToBytes(string text, int maxBytes)
    {
        var kept = 0;
        var bytes = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (bytes + runeBytes > maxBytes) break;

            bytes += runeBytes;
            kept += rune.Utf16SequenceLength;
        }

        return text[..kept];
    }

    /// <summary>The glob that finds candidate temp files. Always confirm a hit with <see cref="IsSibling"/>.</summary>
    /// <remarks>
    /// Every other staged-then-renamed write in this project sweeps its own orphans, and each says
    /// why: a process killed between staging and rename leaves one behind forever. This one stages
    /// inside a directory the USER browses, which is what makes it worth both sweeping and hiding —
    /// an abandoned 600 MB <c>report.pdf.remexnew-…</c> showing up on the phone is not something
    /// anyone can be expected to interpret.
    /// </remarks>
    private const string SiblingGlob = "*.remexnew-*";

    /// <summary>
    /// Whether a name is one this service produced — the marker plus exactly 32 hex, at the end.
    /// </summary>
    /// <remarks>
    /// ANCHORED, BECAUSE BOTH CONSUMERS ACT ON A MATCH AND ONE OF THEM DELETES. A loose
    /// "contains .remexnew-" also matches a file the user named themselves — <c>design.remexnew-v2.psd</c>
    /// is a perfectly ordinary name — and that file would then be hidden from every browse listing
    /// with no indication, and unlinked by the next sweep of its directory. Hiding a user's file is
    /// worse than showing a temp one: a visible temp file is confusing and self-resolving, a hidden
    /// one is unreachable, and here it was also unrecoverable.
    /// </remarks>
    internal static bool IsSibling(string name)
    {
        const int tokenLength = 32;
        const string marker = ".remexnew-";

        if (name.Length < marker.Length + tokenLength) return false;

        var token = name.AsSpan(name.Length - tokenLength);
        if (!name.AsSpan(name.Length - tokenLength - marker.Length, marker.Length).SequenceEqual(marker))
        {
            return false;
        }

        foreach (var c in token)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        return true;
    }

    /// <summary>How long an abandoned sibling is left alone before it is assumed dead.</summary>
    /// <remarks>
    /// Long enough that a concurrent transfer's in-flight temp is never swept out from under it. A
    /// cross-volume copy is bounded by the transfer cap, so this is generous rather than tuned.
    /// </remarks>
    private static readonly TimeSpan AbandonedSiblingAge = TimeSpan.FromHours(12);

    private void SweepAbandonedSiblings(string? directory)
    {
        if (directory is null || !Directory.Exists(directory)) return;

        try
        {
            var cutoff = DateTime.UtcNow - AbandonedSiblingAge;
            foreach (var orphan in Directory.EnumerateFiles(directory, SiblingGlob))
            {
                // The glob is the cheap filter; IsSibling is the one that decides. Deleting on the
                // glob alone would take a user's own design.remexnew-v2.psd with it.
                if (!IsSibling(Path.GetFileName(orphan))) continue;

                if (File.GetLastWriteTimeUtc(orphan) < cutoff) TryDelete(orphan);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not sweep abandoned promotion temp files in {Directory}.", directory);
        }
    }

    /// <summary>
    /// Replaces <paramref name="destination"/> with <paramref name="from"/>, atomically.
    /// </summary>
    /// <remarks>
    /// The rethrow exists for the message. Replacing a file that another process holds open without
    /// <c>FileShare.Delete</c> surfaces from <c>MoveFileEx</c> as
    /// <see cref="UnauthorizedAccessException"/> — "Access to the path is denied" — which the client
    /// then shows as <c>Verified but could not be saved: Access to the path is denied</c>. That reads
    /// as a permissions problem with the shared folder, and the commonest cause is not that at all:
    /// it is uploading a file that already lives in the folder being uploaded to, where the client's
    /// own read handle is what blocks the replace (RemEx-cojhy).
    /// </remarks>
    private static void MoveIntoPlace(string from, string destination)
    {
        try
        {
            File.Move(from, destination, overwrite: true);
        }
        // The two not-found subtypes are deliberately let through unwrapped. Both derive from
        // IOException and File.Move throws them when the SOURCE is gone — an antivirus quarantining
        // the staging file, say. Flattening those into "the destination may be open in another
        // program" would be a confident diagnosis of the wrong file, which is the exact failure this
        // message exists to stop.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   && ex is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new IOException(
                $"'{Path.GetFileName(destination)}' could not be replaced. It may be open in another "
                + "program — including this transfer, if the file being sent is the one already in "
                + "this folder — or its permissions may not allow it to be changed.",
                ex);
        }
    }

    /// <summary>Best-effort delete of a temp file this service owns.</summary>
    /// <remarks>
    /// Swallows on purpose: this runs from a catch that is about to rethrow the real failure, and
    /// masking that with a cleanup error would be worse. It logs because it is the only thing between
    /// a failed transfer and permanent litter in a folder the user can see.
    /// </remarks>
    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove the promotion temp file {Path}; it will be swept later.", path);
        }
    }

    public Task DeleteAsync(string rootId, string relativePath, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        if (!root.CanDelete)
            throw new UnauthorizedAccessException($"Deletions are not permitted in '{root.DisplayName}'.");

        var resolved = RefuseRootItself(ResolvePath(rootId, relativePath), root, relativePath);

        if (Directory.Exists(resolved))
            Directory.Delete(resolved, recursive: true);
        else if (File.Exists(resolved))
            File.Delete(resolved);
        else
            throw new FileNotFoundException($"'{relativePath}' not found in root '{root.DisplayName}'.");

        return Task.CompletedTask;
    }

    public Task RenameAsync(string rootId, string relativePath, string newName, CancellationToken ct)
    {
        // "." and ".." would land the rename on the parent or the root itself.
        if (!FilePathValidation.IsValidFileName(newName, out _))
            throw new ArgumentException("New name is invalid.");

        var root = GetConfiguredRoot(rootId);
        if (!root.CanRename)
            throw new UnauthorizedAccessException($"Renames are not permitted in '{root.DisplayName}'.");

        var resolved = RefuseRootItself(ResolvePath(rootId, relativePath), root, relativePath);
        var parentDir = Path.GetDirectoryName(resolved)
            ?? throw new InvalidOperationException("Cannot rename a root path.");
        var destination = Path.Combine(parentDir, newName);

        if (Directory.Exists(resolved))
            Directory.Move(resolved, destination);
        else if (File.Exists(resolved))
            File.Move(resolved, destination, overwrite: false);
        else
            throw new FileNotFoundException($"'{relativePath}' not found in root '{root.DisplayName}'.");

        return Task.CompletedTask;
    }

    public Task<string> ComputeSha256Async(string rootId, string relativePath, CancellationToken ct)
        => ComputeSha256Core(ResolvePath(rootId, relativePath), rootId, relativePath, ct);

    /// <summary>Volume-mode counterpart of <see cref="ComputeSha256Async"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<string> ComputeVolumeSha256Async(string volumeAbsolutePath, string relativePath, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        return ComputeSha256Core(resolved, volumeAbsolutePath, relativePath, ct);
    }

    private static async Task<string> ComputeSha256Core(string resolved, string rootDisplay, string relativePath, CancellationToken ct)
    {
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"File not found in shared root '{rootDisplay}': {relativePath}");

        using var sha = System.Security.Cryptography.SHA256.Create();
        await using var stream = new FileStream(
            resolved, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToBase64String(hash);
    }

    public Task<IReadOnlyList<FileSharedRoot>> AddRootFromPathAsync(string sourceRootId, string sourceRelativePath, CancellationToken ct)
    {
        // Resolve the SOURCE (parent) root up front: a root derived from an existing shared root MUST
        // inherit that parent's permission flags rather than being granted full read/write/delete. The
        // old code hardcoded IsWritable/CanRename/CanMove/CanDelete = true, so a paired client could
        // browse a read-only default root (Documents/Desktop/Pictures/Downloads), pick a subfolder, and
        // re-pin it as a fully writable/deletable root — silently defeating the read-only designation and
        // gaining overwrite/delete over the user's files there (VULN-4, RemEx-s032.4). Inheriting the
        // parent flags keeps a read-only subtree read-only; capabilities may narrow along the derivation
        // chain but never widen.
        var parent = GetConfiguredRoot(sourceRootId);

        var absolutePath = ResolvePath(sourceRootId, sourceRelativePath);
        if (!Directory.Exists(absolutePath))
            throw new DirectoryNotFoundException($"Directory does not exist: {absolutePath}");

        var roots = LoadConfiguredRoots().ToList();
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (roots.Any(r => r.AbsolutePath.Equals(absolutePath, pathComparison)))
            throw new InvalidOperationException("This folder is already a shared root.");

        var displayName = Path.GetFileName(absolutePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var rootId = $"custom_{Guid.NewGuid():N}";

        roots.Add(new ConfiguredRoot
        {
            RootId = rootId,
            DisplayName = displayName,
            AbsolutePath = absolutePath,
            // Inherit the parent root's capability flags — never widen them. A writable parent yields a
            // writable derived root; a read-only parent yields a read-only derived root.
            IsWritable = parent.IsWritable,
            CanRename = parent.CanRename,
            CanMove = parent.CanMove,
            CanDelete = parent.CanDelete,
            // CanRemoveRoot is a UI/management flag (the user may un-share what they chose to share), not a
            // filesystem-write capability, so a derived root is always individually removable. This grants
            // no access to file contents and is safe to keep true even for a read-only subtree.
            CanRemoveRoot = true,
        });

        SaveConfiguredRoots(roots);
        return Task.FromResult<IReadOnlyList<FileSharedRoot>>(MapToSharedRoots(roots));
    }

    public Task<IReadOnlyList<FileSharedRoot>> RemoveRootAsync(string rootId, CancellationToken ct)
    {
        var roots = LoadConfiguredRoots().ToList();
        var target = roots.FirstOrDefault(r => r.RootId == rootId)
            ?? throw new InvalidOperationException($"Shared root '{rootId}' not found.");

        if (!target.CanRemoveRoot)
            throw new UnauthorizedAccessException($"The root '{target.DisplayName}' cannot be removed.");

        roots.RemoveAll(r => r.RootId == rootId);
        SaveConfiguredRoots(roots);
        return Task.FromResult<IReadOnlyList<FileSharedRoot>>(MapToSharedRoots(roots));
    }

    // ── 2.1 File Sharing Overhaul (protocolVersion 3) — WP3: file-manager ops ──
    // Copy / move / mkdir / search / metadata / thumbnail. All paths are resolved through the centralized
    // FilePathValidation helper (plan §2) so the root-escape + Linux system denylist rules are identical to
    // browse/transfer. Permission flags: copy/mkdir require IsWritable; move additionally requires the
    // (previously unwired) CanMove flag.

    /// <summary>
    /// Copies within a root, honouring a client's answer to a filename collision (RemEx-6vd8).
    /// </summary>
    /// <returns>The name actually used, when "keep both" renamed it; otherwise null.</returns>
    public Task<string?> CopyAsync(string rootId, string relativePath, string destinationRelativePath, bool overwrite, CancellationToken ct, string? conflictResolution = null)
    {
        var root = GetConfiguredRoot(rootId);
        if (!root.IsWritable)
            throw new UnauthorizedAccessException($"Copies are not permitted in '{root.DisplayName}' (read-only).");

        var source = FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName);
        var destination = RefuseRootItself(
            FilePathValidation.ResolveWithinRoot(root.AbsolutePath, destinationRelativePath, root.DisplayName),
            root, destinationRelativePath);

        if (PathsEqual(source, destination))
            throw new IOException("Source and destination are the same.");

        EnsureParentDirectory(destination);

        // RESOLVED AFTER the destination has been confined to the root, never before - doing it on
        // the raw request would hand path composition back to the untrusted side.
        //
        // The resolver RE-CHECKS containment rather than inheriting it, and review proved that is not
        // redundant: ResolveWithinRoot maps "/" and "." to the root ITSELF, whose parent is outside
        // the share, so a sibling rename there escaped entirely.
        // A CASE-BLIND MOUNT UNDER A LINUX HOST GETS ONE SECOND CHANCE (RemEx-2knx). Ordinal is the
        // right comparison for ext4 and the wrong one for SMB, exFAT or ntfs-3g, and nothing can tell
        // them apart in advance without probing. This does not probe: it re-resolves only once the
        // mount has contradicted the listing, which is the same deterministic condition that used to
        // hand the user the identical taken name on every retry.
        var plan = ConflictResolver.ResolveAllowingForACaseBlindMount(
            conflictResolution,
            destination,
            root.AbsolutePath,
            overwrite,
            ListDirectoryNames,
            ConflictResolver.HostFileSystemIsCaseSensitive,
            IsOccupied);

        destination = plan.DestinationPath;
        overwrite = plan.Overwrite;

        if (File.Exists(source))
        {
            if (Directory.Exists(destination))
                throw Occupied(plan, FileConflictException.DifferentKindExists);
            if (File.Exists(destination) && !overwrite)
                throw Occupied(plan, FileConflictException.FileExists);
            RunRenamedCreate(plan, () => File.Copy(source, destination, overwrite));
        }
        else if (Directory.Exists(source))
        {
            if (IsDestinationInsideSource(source, destination))
                throw new IOException("Cannot copy a folder into itself.");
            if (Directory.Exists(destination) && !overwrite)
                throw Occupied(plan, FileConflictException.DirectoryExists);

            // A FILE STANDING WHERE A FOLDER IS GOING — the last collision path that carried no
            // code. Review found it falling through to CopyDirectoryRecursive, which surfaces a raw
            // OS IOException the client cannot branch on, so the sheet never opened for it.
            if (File.Exists(destination))
                throw Occupied(plan, FileConflictException.DifferentKindExists);

            RunRenamedCreate(plan, () => CopyDirectoryRecursive(source, destination, overwrite, ct));
        }
        else
        {
            throw new FileNotFoundException($"'{relativePath}' not found in root '{root.DisplayName}'.");
        }

        return Task.FromResult(plan.ResolvedName);
    }

    /// <summary>
    /// Moves within a root, honouring a client's answer to a filename collision (RemEx-6vd8).
    /// </summary>
    /// <returns>The name actually used, when "keep both" renamed it; otherwise null.</returns>
    public Task<string?> MoveAsync(string rootId, string relativePath, string destinationRelativePath, bool overwrite, CancellationToken ct, string? conflictResolution = null)
    {
        var root = GetConfiguredRoot(rootId);
        if (!root.CanMove)
            throw new UnauthorizedAccessException($"Moves are not permitted in '{root.DisplayName}'.");

        // An overwriting move of a folder onto the root would recursively delete the whole share first.
        var source = RefuseRootItself(
            FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName),
            root, relativePath);
        var destination = RefuseRootItself(
            FilePathValidation.ResolveWithinRoot(root.AbsolutePath, destinationRelativePath, root.DisplayName),
            root, destinationRelativePath);

        if (PathsEqual(source, destination))
            throw new IOException("Source and destination are the same.");

        EnsureParentDirectory(destination);

        // RESOLVED AFTER the destination has been confined to the root, never before - doing it on
        // the raw request would hand path composition back to the untrusted side.
        //
        // The resolver RE-CHECKS containment rather than inheriting it, and review proved that is not
        // redundant: ResolveWithinRoot maps "/" and "." to the root ITSELF, whose parent is outside
        // the share, so a sibling rename there escaped entirely.
        // A CASE-BLIND MOUNT UNDER A LINUX HOST GETS ONE SECOND CHANCE (RemEx-2knx). Ordinal is the
        // right comparison for ext4 and the wrong one for SMB, exFAT or ntfs-3g, and nothing can tell
        // them apart in advance without probing. This does not probe: it re-resolves only once the
        // mount has contradicted the listing, which is the same deterministic condition that used to
        // hand the user the identical taken name on every retry.
        var plan = ConflictResolver.ResolveAllowingForACaseBlindMount(
            conflictResolution,
            destination,
            root.AbsolutePath,
            overwrite,
            ListDirectoryNames,
            ConflictResolver.HostFileSystemIsCaseSensitive,
            IsOccupied);

        destination = plan.DestinationPath;
        overwrite = plan.Overwrite;

        if (File.Exists(source))
        {
            if (Directory.Exists(destination))
                throw Occupied(plan, FileConflictException.DifferentKindExists);
            if (File.Exists(destination))
            {
                if (!overwrite)
                    throw Occupied(plan, FileConflictException.FileExists);
                File.Delete(destination);
            }

            // PROBED LIKE COPY, and move is the branch that needed it more. Copy gained this in
            // RemEx-cirk while move kept composing a name it never checked, so the identical request
            // produced a coded, answerable refusal one way and a raw OS error the other - "the
            // filename, directory name, or volume label syntax is incorrect" - which the client
            // cannot branch on, so no sheet opened at all.
            //
            // ORDER IS THE SAFETY PROPERTY HERE. RunRenamedCreate throws BEFORE it runs the
            // operation, so a name that turns out to be unusable or already taken leaves the source
            // exactly where it was. A move that failed after deleting its source would be the one
            // unrecoverable outcome in this file THAT NOBODY ASKED FOR - DeleteAsync and an
            // overwriting move are equally irreversible, but the user requested those.
            RunRenamedCreate(plan, () =>
            {
                if (AreSameVolume(source, destination))
                {
                    File.Move(source, destination);
                }
                else
                {
                    // Cross-volume move: File.Move can throw across devices, so realize it as
                    // copy+delete. The source delete stays INSIDE the probed operation, so it is
                    // reached only once the copy has actually succeeded.
                    //
                    // PASSING overwrite RATHER THAN A LITERAL true, which review caught as the last
                    // path where keep-both could still destroy something. Under keep-both overwrite
                    // is always false, so if the invented name gets claimed between the probe
                    // releasing it and this line, the copy REFUSES - which is what the same-drive
                    // path and CopyAsync already do. A hardcoded true overwrote it instead. On the
                    // plain-overwrite path the value is true anyway and the destination was already
                    // removed above, so nothing else changes.
                    File.Copy(source, destination, overwrite);
                    File.Delete(source);
                }
            });
        }
        else if (Directory.Exists(source))
        {
            if (IsDestinationInsideSource(source, destination))
                throw new IOException("Cannot move a folder into itself.");
            if (Directory.Exists(destination))
            {
                if (!overwrite)
                    throw Occupied(plan, FileConflictException.DirectoryExists);
                Directory.Delete(destination, recursive: true);
            }
            else if (File.Exists(destination))
            {
                // A FILE STANDING WHERE A FOLDER IS GOING, REFUSED UNCONDITIONALLY — the overwrite
                // flag does not reach this. Review caught two things here: it reported the plain
                // collision code, and it honoured overwrite by DELETING the user's file to make room
                // for a directory.
                //
                // Copy already refused this outright; move did not, so the same request destroyed a
                // file on one path and was rejected on the other. The bead's own principle is that
                // the HOST decides rather than trusting the client to withhold a button, and this is
                // an unrecoverable delete of a different kind of thing than the user was moving.
                // Making move agree with copy is the reading that cannot lose data.
                throw Occupied(plan, FileConflictException.DifferentKindExists);
            }

            RunRenamedCreate(plan, () =>
            {
                if (AreSameVolume(source, destination))
                {
                    Directory.Move(source, destination);
                }
                else
                {
                    // Cross-volume directory move: Directory.Move fails across devices, so copy then
                    // delete. As above, the source is removed only after the copy has succeeded,
                    // and overwrite is passed through rather than forced for the reason given above.
                    CopyDirectoryRecursive(source, destination, overwrite, ct);
                    Directory.Delete(source, recursive: true);
                }
            });
        }
        else
        {
            throw new FileNotFoundException($"'{relativePath}' not found in root '{root.DisplayName}'.");
        }

        return Task.FromResult(plan.ResolvedName);
    }

    /// <summary>
    /// Reports an occupied destination with the code that fits WHO CHOSE THE NAME.
    /// </summary>
    /// <remarks>
    /// <para>
    /// **THE CODE IS A BUTTON, NOT A SENTENCE (RemEx-nhw2).** When the user named the destination,
    /// "that already exists" is a question they can answer, and the client offers Replace for it.
    /// When "keep both" made the host INVENT the name, the same code is a trap: Replace re-answers
    /// the ORIGINAL request — overwrite the file the user first named — while the sheet is showing
    /// the invented sibling. Somebody who chose keep-both precisely to preserve that file would
    /// destroy it by answering a question about a different one.
    /// </para>
    /// <para>
    /// So a name WE picked reports <c>resolved_name_taken</c>, which carries keep-both and skip and
    /// never replace. Asking again re-lists the directory and takes the next free name.
    /// </para>
    /// <para>
    /// THE MOUNT WHERE THAT RETRY USED NOT TO CONVERGE IS HANDLED NOW (RemEx-2knx). On a
    /// case-INSENSITIVE volume under a Linux host — SMB, exFAT, ntfs-3g — <c>NextAvailableName</c>
    /// compares Ordinal, so it could pick "b (2).txt" while "B (2).txt" was sitting there and the
    /// pre-check rejected it every single time. <c>ResolveAllowingForACaseBlindMount</c> now sees
    /// that contradiction and re-resolves case-insensitively, and where even that cannot find a name
    /// it returns a plain refusal so the user is offered Replace and Skip rather than the same
    /// rejected name again.
    /// </para>
    /// <para>
    /// STILL TRUE FOR THE RECURSIVE CHILD PATH, which that fix does not reach — see the remarks on
    /// <c>CopyDirectoryRecursive</c>, where the non-convergence note is left standing because it is
    /// still accurate there.
    /// </para>
    /// <para>
    /// The kind distinction is dropped for an invented name on purpose. "A folder is where your file
    /// was going" is useful about a destination the user chose; about a sibling they never saw it is
    /// noise, and the answer — pick another name — is the same either way.
    /// </para>
    /// </remarks>
    /// <summary>Whether anything at all sits at that path.</summary>
    /// <remarks>
    /// ONE COPY, USED BY THE RESOLVER'S FALLBACK AND BY THE PROBE (RemEx-2knx). The resolver's notion
    /// of "taken" and <c>RunRenamedCreate</c>'s have to agree: if they drift, the resolver clears a
    /// name the probe then refuses, which is the livelock again with the two halves disagreeing
    /// instead of the mount. No overwrite exemption, because keep-both never overwrites — a plan
    /// carrying a ResolvedName always has Overwrite false, so an invented name is blocked by anything.
    /// </remarks>
    internal static bool IsOccupied(string path) => File.Exists(path) || Directory.Exists(path);

    internal static FileConflictException Occupied(
        ConflictResolutionPlan plan, Func<string, FileConflictException> ifTheUserChoseTheName) =>
        plan.ResolvedName is null
            ? ifTheUserChoseTheName(Path.GetFileName(plan.DestinationPath))
            : FileConflictException.ResolvedNameTaken(plan.ResolvedName);

    /// <summary>
    /// Runs a create whose destination "keep both" renamed, probing the chosen name first and
    /// translating only the PROBE's refusal into its own code.
    /// </summary>
    /// <remarks>
    /// **THE GAP THIS CLOSES (RemEx-cirk), REPRODUCED BEFORE IT WAS FIXED.** NextAvailableName
    /// guarantees the chosen name is ABSENT from the destination; it never guarantees it is
    /// CREATABLE. Measured: a 255-character name creates fine, the same name with " (2)" appended is
    /// 259 and throws — and Windows long-path support does not save it, because the limit breached
    /// is the COMPONENT limit, not the path limit. The user then gets the OS's opaque "filename,
    /// directory name, or volume label syntax is incorrect" AFTER choosing Keep both, which is worse
    /// than getting it before.
    ///
    /// ONLY PROBES THE RENAMED CASE, and probes rather than wraps. When the destination is the one
    /// the caller asked for, an IOException means whatever it has always meant — this code asserts
    /// "the name WE chose is unusable", which can only be true when we chose one. And the operation
    /// itself runs UNWRAPPED, because choosing a name never established that a later failure is
    /// ABOUT that name; only touching the name alone does.
    /// </remarks>
    internal static void RunRenamedCreate(ConflictResolutionPlan plan, Action create)
    {
        if (plan.ResolvedName is null)
        {
            create();
            return;
        }

        // PROBE THE NAME, THEN RUN THE OPERATION UNWRAPPED. The guard this replaces wrapped the
        // WHOLE operation - including a recursive copy over an entire tree - so a disk-full partway
        // through, an ACL denial on a nested child, or a deep CHILD path breaching MAX_PATH all
        // emerged as "the name we chose is unusable". A confident wrong diagnosis, and one the client
        // renders as an offer to rename, which fixes none of those.
        //
        // The precondition (we chose a name) never established the ATTRIBUTION (this failure is
        // about that name). Only a probe does: creating and removing the exact path tests exactly
        // the thing that might be wrong, and asks the OS rather than guessing a length limit - which
        // is the same reason FileConflictNaming refuses to clamp, since ext4 counts 255 BYTES and
        // exFAT and CIFS differ again.
        //
        // DELETE-ON-CLOSE RATHER THAN A finally, and review is the reason. A finally runs on the
        // THROW path too, where CreateNew failed BECAUSE THE PATH ALREADY EXISTS - so the cleanup
        // deleted a file the probe never created, on its way to reporting a name it had just
        // destroyed. Letting the kernel own the lifetime makes "remove only what we made" structural
        // rather than a condition someone can drop later. ON WINDOWS it also closes the window where
        // the process dying between create and delete strands a zero-byte file where the copy is
        // about to land, because the kernel owns the deletion. ON LINUX IT DOES NOT: .NET performs
        // the unlink itself at handle disposal, so a hard kill still strands the file - measured
        // under WSL, not assumed. The consequence is bounded (see below), and no cleanup that could
        // run after a kill exists to fix it anyway.
        //
        // A filesystem that silently ignores delete-on-close - an SMB or FUSE-backed shared root is
        // not hypothetical here - leaves that stray file behind, and the cost is a FAILED COPY rather
        // than mere litter: the create() below runs File.Copy with overwrite false, or
        // CreateDirectory over a file, and hits the leftover. Accepted rather than papered over: a
        // follow-up "delete it if it is still there" check would reopen the exact window this design
        // closed, since another writer can claim the name in between and we delete theirs.
        FileStream? probe = null;
        try
        {
            probe = new FileStream(plan.DestinationPath, FileMode.CreateNew, FileAccess.Write,
                                   FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            // ASK THE FILESYSTEM, NOT THE EXCEPTION TYPE, and the platforms are why. Something
            // OCCUPYING the path is refused as UnauthorizedAccessException on Windows when it is a
            // directory, and as EEXIST - which .NET surfaces as IOException - on Linux, because
            // O_EXCL fails before the kind is ever considered (measured; an earlier version of this
            // comment claimed EISDIR, which is what you get WITHOUT O_EXCL, a call this never
            // makes). No type test can span that. Asking what is actually there can.
            // The same predicate the resolver's fallback consulted, deliberately shared: if these two
            // ever disagree, the resolver clears a name this probe then refuses (RemEx-2knx).
            var occupied = IsOccupied(plan.DestinationPath);

            if (occupied)
            {
                // TAKEN, NOT UNUSABLE, and the difference is whether asking again can work. This name
                // is perfectly creatable; something simply got there first. Retrying keep-both
                // re-lists and picks the next free name, so the client can offer that - which
                // resolved_name_unusable, a Skip-only dead end, could not (RemEx-od7s).
                //
                // NOT destination_exists either, however true that sentence is. That code unlocks
                // Replace, and Replace re-answers the ORIGINAL request - overwrite the destination
                // the user first named - while the sheet is showing this invented sibling. A user
                // who chose keep-both precisely to protect the original would destroy it by
                // answering a question about a different file.
                throw FileConflictException.ResolvedNameTaken(plan.ResolvedName);
            }

            if (ex is not (UnauthorizedAccessException or DirectoryNotFoundException))
            {
                // REPORTED AS AN UNUSABLE NAME EVEN WHEN IT IS MERELY TAKEN, and that is a deliberate
                // under-claim (RemEx-od7s). "That name is taken" is the truer sentence, but the only
                // existing code carrying it is destination_exists, and the client unlocks REPLACE for
                // that. Replace re-answers the ORIGINAL request - overwrite b.txt - while the sheet
                // is naming the sibling b (2).txt, so a user who chose "keep both" to protect b.txt
                // would destroy it by answering a question about a different file. resolved_name_
                // unusable is Skip-only, so it costs a retry - and, until RemEx-od7s, a body string
                // that names the WRONG CAUSE, since the client renders this code as "this name is
                // too long for the destination folder". A wrong cause the user can recover from
                // still beats a right one wired to a button that deletes their file. RemEx-od7s adds
                // a code that can say "taken" AND offer keep-both safely.
                throw FileConflictException.ResolvedNameUnusable(plan.ResolvedName, ex);
            }

            // FALLING THROUGH TO THE OPERATION IS THE POINT of what is left: nothing is in the way,
            // so a denial or a missing parent is a property of the FOLDER rather than of the name we
            // picked - the same denial, and the same missing parent, would meet any name at all. The
            // operation below hits them too and reports them honestly.
            //
            // THE PROBE IS ALWAYS A FILE, even when the operation will create a DIRECTORY, so that
            // nobody re-derives this: a folder granting FILE_ADD_SUBDIRECTORY while denying
            // FILE_ADD_FILE lands exactly here - UnauthorizedAccessException, nothing occupying the
            // path - and falls through, so the directory copy proceeds and reports for itself. No
            // configuration is known where file creation is refused by some OTHER type while
            // directory creation would have succeeded, which is the only case this would misjudge.
            //
            // THE ONE CASE THE THROW ABOVE STILL OVER-CLAIMS, stated rather than hidden: a
            // volume-level refusal - a full disk, an exhausted quota, a read-only mount - arrives as
            // a bare IOException with nothing at the path, and lands there as a name verdict.
            // Separating it means sniffing HResults per platform, which is the guessing this code
            // refuses to do; the exposure is one zero-byte create rather than a whole recursive copy.
        }

        // DISPOSED OUTSIDE THE CLASSIFYING CATCH, so "everything in that catch means the OPEN failed"
        // holds without exception. Inside a using, a disposal failure - delete-on-close refused at
        // handle close - would run the classifier with the probe's OWN file still on disk, and it
        // would dutifully report a squatter that is us. Out here a disposal failure propagates raw,
        // which is honest: nothing about it is a verdict on the name.
        probe?.Dispose();

        create();
    }

    /// <summary>
    /// The bare names already present in <paramref name="directory"/>, for conflict renaming.
    /// </summary>
    /// <remarks>
    /// FILES AND FOLDERS TOGETHER, because a name is taken either way — offering "report (2)" as a
    /// free name when a FOLDER called "report (2)" is sitting there produces the collision the
    /// rename existed to avoid, one step later and with the user believing it was handled.
    ///
    /// A directory that cannot be listed yields nothing, which makes every candidate look free. That
    /// is the safe direction: the operation then proceeds and fails on the real filesystem with the
    /// ordinary collision error, rather than this method deciding an outcome it could not see.
    /// </remarks>
    private static IReadOnlyList<string> ListDirectoryNames(string directory)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directory)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    public Task CreateDirectoryAsync(string rootId, string relativePath, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        if (!root.IsWritable)
            throw new UnauthorizedAccessException($"New folders are not permitted in '{root.DisplayName}' (read-only).");

        var resolved = FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName);

        // MKDIR IS REFUSAL-ONLY, AND THAT IS A LIMIT WORTH STATING. Both throws below carry a
        // conflict code, but this method takes no conflictResolution and the handler passes
        // none - so a client that offers Replace or Keep both here gets the same refusal back.
        // The codes are still right (they say WHY, and "skip" is a valid answer to both), but a
        // client must not present the retry actions on this operation. RemEx-agpn carries that.
        if (Directory.Exists(resolved))
            throw FileConflictException.DirectoryExists(Path.GetFileName(resolved));

        // A FILE STANDING WHERE A FOLDER IS GOING is the different-kind case here too, and review
        // caught it reporting the plain collision code — which would have had the sheet offer
        // "Replace" for a mkdir blocked by a file, i.e. deleting the user's file to make a folder.
        // The physical situation is identical to the copy/move branches, so the code must be.
        if (File.Exists(resolved))
            throw FileConflictException.DifferentKindExists(Path.GetFileName(resolved));

        Directory.CreateDirectory(resolved);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FileSearchEntry>> SearchAsync(
        string rootId, string relativePath, string query, int maxResults, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        var task = SearchCore(Path.GetFullPath(root.AbsolutePath), root.DisplayName, relativePath, query, maxResults, out var finished, ct);
        if (!finished)
            _logger.LogInformation(
                "Search in root {RootId} stopped after {Budget} entries; results may be incomplete.",
                rootId, FileTransferLimits.ManifestCountBudgetEntries);
        return task;
    }

    /// <summary>Volume-mode counterpart of <see cref="SearchAsync"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<IReadOnlyList<FileSearchEntry>> SearchVolumeAsync(
        string volumeAbsolutePath, string relativePath, string query, int maxResults, CancellationToken ct)
    {
        var rootPath = Path.GetFullPath(volumeAbsolutePath);
        var task = SearchCore(rootPath, volumeAbsolutePath, relativePath, query, maxResults, out var finished, ct);
        if (!finished)
            _logger.LogInformation(
                "Search in volume {Volume} stopped after {Budget} entries; results may be incomplete.",
                volumeAbsolutePath, FileTransferLimits.ManifestCountBudgetEntries);
        return task;
    }

    private static Task<IReadOnlyList<FileSearchEntry>> SearchCore(
        string rootPath, string rootDisplay, string relativePath, string query, int maxResults, out bool finished, CancellationToken ct)
    {
        finished = true;
        var baseDir = FilePathValidation.ResolveWithinRoot(rootPath, relativePath, rootDisplay);

        var cap = maxResults <= 0
            ? FileTransferLimits.SearchMaxResults
            : Math.Min(maxResults, FileTransferLimits.SearchMaxResults);

        var results = new List<FileSearchEntry>(Math.Min(cap, 64));
        if (!string.IsNullOrWhiteSpace(query) && Directory.Exists(baseDir))
            finished = SearchSubtree(rootPath, baseDir, query, cap, FileTransferLimits.ManifestCountBudgetEntries, results, ct);

        return Task.FromResult<IReadOnlyList<FileSearchEntry>>(results);
    }

    // ── Folder transfer: subtree enumeration (RemEx-q3twg) ──

    public Task<FileManifestPage> EnumerateSubtreeAsync(
        string rootId, string relativePath, string? cursor, int maxEntries, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        return ManifestCore(Path.GetFullPath(root.AbsolutePath), root.DisplayName, relativePath, cursor, maxEntries, ct);
    }

    /// <summary>Volume-mode counterpart of <see cref="EnumerateSubtreeAsync"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<FileManifestPage> EnumerateVolumeSubtreeAsync(
        string volumeAbsolutePath, string relativePath, string? cursor, int maxEntries, CancellationToken ct)
    {
        var rootPath = Path.GetFullPath(volumeAbsolutePath);
        return ManifestCore(rootPath, volumeAbsolutePath, relativePath, cursor, maxEntries, ct);
    }

    /// <summary>
    /// Walks the subtree pre-order, emitting at most one page and returning the cursor that resumes
    /// exactly where it stopped. Directories are emitted in their own right so an empty folder is
    /// recreated on the receiving side rather than silently dropped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>THE WALK IS STATELESS BETWEEN PAGES</b>, which is why the cursor carries a path rather than a
    /// session id: pages then survive a reconnect and a host restart, and an abandoned enumeration
    /// costs nothing to forget. The price is that each page re-descends the cursor path — bounded by
    /// tree DEPTH, not by tree size, because <see cref="ManifestWalk"/> skips whole sibling ranges by
    /// name comparison instead of re-emitting them.
    /// </para>
    /// <para>
    /// <b>ORDER IS ORDINAL BY NAME AND MUST STAY THAT WAY.</b> The cursor is only meaningful against a
    /// deterministic sequence; a culture-sensitive or filesystem-supplied order would silently skip or
    /// repeat entries across a page boundary, and the client — which is only consuming a flat list —
    /// would have no way to notice.
    /// </para>
    /// </remarks>
    private static Task<FileManifestPage> ManifestCore(
        string rootPath, string rootDisplay, string relativePath, string? cursor, int maxEntries, CancellationToken ct)
    {
        var baseDir = FilePathValidation.ResolveWithinRoot(rootPath, relativePath, rootDisplay);
        if (!Directory.Exists(baseDir))
            throw new DirectoryNotFoundException($"'{relativePath}' is not a folder in root '{rootDisplay}'.");

        var pageSize = maxEntries <= 0
            ? FileTransferLimits.ManifestDefaultEntriesPerPage
            : Math.Min(maxEntries, FileTransferLimits.ManifestMaxEntriesPerPage);

        var baseRelative = ToManifestBase(rootPath, baseDir);
        var (emittedBefore, cursorPath) = ParseManifestCursor(cursor);
        var cursorSegments = ToBaseRelativeCursorSegments(cursorPath, baseRelative);
        if (cursorSegments is null)
            emittedBefore = 0;

        var state = new ManifestState
        {
            PageSize = pageSize,
            EmittedBefore = emittedBefore,
        };

        ManifestWalk(new DirectoryInfo(baseDir), baseRelative, cursorSegments, 0, state, ct);

        var isFirstPage = cursorSegments is null || cursorSegments.Length == 0;
        long? files = null, directories = null, bytes = null;
        var totalsComplete = false;
        if (isFirstPage)
        {
            var counted = CountSubtree(new DirectoryInfo(baseDir), ct);
            files = counted.Files;
            directories = counted.Directories;
            bytes = counted.Bytes;
            totalsComplete = counted.Complete;
        }

        return Task.FromResult(new FileManifestPage
        {
            Entries = state.Entries,
            NextCursor = state.Truncated || !state.MorePending
                ? null
                : FormatManifestCursor(state.EmittedBefore + state.Entries.Count, state.LastPath!),
            TotalFiles = files,
            TotalDirectories = directories,
            TotalBytes = bytes,
            TotalsComplete = totalsComplete,
            Truncated = state.Truncated,
        });
    }

    /// <summary>Root-relative form of the enumerated base, or the empty string when it IS the root.</summary>
    private static string ToManifestBase(string rootPath, string baseDir)
    {
        var relative = ToRootRelative(rootPath, baseDir);
        return relative is "." or "/" ? string.Empty : relative.Trim('/');
    }

    /// <summary>
    /// Mutable walk state. <see cref="MorePending"/> is the single source of truth for whether a cursor
    /// is owed: a page that ended because it filled up has more to give, one that simply ran out does not.
    /// </summary>
    private sealed class ManifestState
    {
        public required int PageSize { get; init; }
        public required long EmittedBefore { get; init; }
        public List<FileManifestEntry> Entries { get; } = [];
        /// <summary>Root-relative path of the last entry emitted on this page.</summary>
        public string? LastPath { get; set; }
        /// <summary>Set when <see cref="FileTransferLimits.ManifestMaxTotalEntries"/> stopped the walk.</summary>
        public bool Truncated { get; set; }
        /// <summary>True once this page is full (or the walk was truncated) and unwinding should stop.</summary>
        public bool Full => Truncated || Entries.Count >= PageSize;
        /// <summary>
        /// True when the walk stopped because the page filled rather than because the subtree ended —
        /// the ONLY case in which a next cursor is meaningful.
        /// </summary>
        public bool MorePending => !Truncated && LastPath is not null && Entries.Count >= PageSize;
    }

    /// <summary>
    /// Emits one directory's children in ordinal name order, recursing depth-first. When
    /// <paramref name="cursorSegments"/> is non-null the walk is positioning rather than emitting: names
    /// ordering before the cursor segment at this <paramref name="depth"/> are skipped outright, the name
    /// equal to it is descended into (it was emitted on an earlier page), and everything after it resumes
    /// ordinary emission.
    /// </summary>
    private static void ManifestWalk(
        DirectoryInfo dir, string dirRelative, string[]? cursorSegments, int depth, ManifestState state, CancellationToken ct)
    {
        if (state.Full)
            return;

        ct.ThrowIfCancellationRequested();

        FileSystemInfo[] children;
        try
        {
            children = dir.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable subtree is skipped, not fatal — the same choice SearchSubtree makes. The
            // alternative fails a whole folder transfer because one directory said no.
            return;
        }

        Array.Sort(children, static (a, b) => string.CompareOrdinal(a.Name, b.Name));

        var onCursorPath = cursorSegments is not null && depth < cursorSegments.Length;

        foreach (var child in children)
        {
            if (state.Full)
                return;
            ct.ThrowIfCancellationRequested();

            // Reparse points are not followed. A directory symlink can point back above the base or at
            // itself, and either one turns a bounded enumeration into a walk that never ends.
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            if (FilePathValidation.IsRestrictedSystemPath(child.FullName))
                continue;

            var childRelative = dirRelative.Length == 0 ? child.Name : $"{dirRelative}/{child.Name}";
            var isDirectory = child is DirectoryInfo;

            if (onCursorPath)
            {
                var comparison = string.CompareOrdinal(child.Name, cursorSegments![depth]);
                if (comparison < 0)
                    continue;

                if (comparison == 0)
                {
                    var isCursorLeaf = depth == cursorSegments.Length - 1;
                    if (isDirectory)
                    {
                        // Either this directory contains the cursor (descend, still positioning), or it IS
                        // the cursor — in which case its children are the next thing owed to the client.
                        ManifestWalk(
                            (DirectoryInfo)child,
                            childRelative,
                            isCursorLeaf ? null : cursorSegments,
                            isCursorLeaf ? 0 : depth + 1,
                            state,
                            ct);
                    }

                    // The cursor entry itself was emitted on the previous page; never emit it twice.
                    continue;
                }

                // Past the cursor at this level: this sibling and every later one is new, and so is
                // everything beneath them.
                onCursorPath = false;
                cursorSegments = null;
            }

            if (state.EmittedBefore + state.Entries.Count >= FileTransferLimits.ManifestMaxTotalEntries)
            {
                state.Truncated = true;
                return;
            }

            state.Entries.Add(new FileManifestEntry
            {
                RelativePath = childRelative,
                IsDirectory = isDirectory,
                SizeBytes = child is FileInfo file ? file.Length : 0,
                ModifiedUnixMs = ToUnixMs(child.LastWriteTimeUtc),
            });
            state.LastPath = childRelative;

            if (isDirectory)
                ManifestWalk((DirectoryInfo)child, childRelative, null, 0, state, ct);
        }
    }

    /// <summary>
    /// Cursor format: <c>{entriesEmittedSoFar}|{lastRelativePath}</c>, where the path is ROOT-relative
    /// (the same string as that entry's <c>relativePath</c>, base prefix included; see
    /// <see cref="ToBaseRelativeCursorSegments"/>). Opaque to clients by contract —
    /// the count rides along only so the whole-enumeration ceiling can be enforced without the host
    /// keeping per-request state. A malformed cursor restarts from the beginning rather than throwing:
    /// it is client-supplied text, and the walk it positions grants nothing the request did not already.
    /// </summary>
    private static (long EmittedBefore, string? Path) ParseManifestCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return (0, null);

        var separator = cursor.IndexOf('|');
        // Invariant: the cursor is a wire token this host formats and the peer echoes back, so the
        // two ends must agree on it whatever locale either is running under.
        if (separator <= 0
            || !long.TryParse(cursor.AsSpan(0, separator), NumberStyles.Integer, CultureInfo.InvariantCulture, out var emitted)
            || emitted < 0)
            return (0, null);

        var path = cursor[(separator + 1)..];
        return string.IsNullOrEmpty(path) ? (0, null) : (emitted, path);
    }

    private static string FormatManifestCursor(long emitted, string lastPath) => $"{emitted}|{lastPath}";

    /// <summary>
    /// Turns the cursor's path into the segments <see cref="ManifestWalk"/> positions by. The cursor path
    /// is ROOT-relative (it is the last emitted entry's <see cref="FileManifestEntry.RelativePath"/>, base
    /// prefix included), but the walk starts at the base and compares segment 0 with the BASE's children,
    /// so the <c>{base}/</c> prefix is stripped first (RemEx-pp4cm C1). Without that, every page after the
    /// first of a non-root folder compared the base's own name with its children and either repeated page
    /// one until the total cap or silently skipped entries. A cursor that does not lie under the base — or
    /// names the base itself — is not one this walk produced, so it restarts like a malformed cursor.
    /// </summary>
    private static string[]? ToBaseRelativeCursorSegments(string? cursorPath, string baseRelative)
    {
        if (string.IsNullOrEmpty(cursorPath))
            return null;

        var withinBase = cursorPath;
        if (baseRelative.Length > 0)
        {
            var prefix = baseRelative + "/";
            if (!cursorPath.StartsWith(prefix, StringComparison.Ordinal))
                return null;
            withinBase = cursorPath[prefix.Length..];
        }

        var segments = withinBase.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 0 ? null : segments;
    }

    /// <summary>
    /// Counts the whole subtree for the first page's totals, giving up at
    /// <see cref="FileTransferLimits.ManifestCountBudgetEntries"/> and reporting the numbers as lower
    /// bounds. Iterative so a pathological depth cannot overflow the stack in the one place a folder
    /// transfer has not yet moved a single byte.
    /// </summary>
    private static (long Files, long Directories, long Bytes, bool Complete) CountSubtree(DirectoryInfo baseDir, CancellationToken ct)
    {
        long files = 0, directories = 0, bytes = 0, visited = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(baseDir);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();

            FileSystemInfo[] children;
            try
            {
                children = dir.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (FilePathValidation.IsRestrictedSystemPath(child.FullName))
                    continue;

                if (++visited > FileTransferLimits.ManifestCountBudgetEntries)
                    return (files, directories, bytes, false);

                if (child is DirectoryInfo subdirectory)
                {
                    directories++;
                    pending.Push(subdirectory);
                }
                else if (child is FileInfo file)
                {
                    files++;
                    bytes += file.Length;
                }
            }
        }

        return (files, directories, bytes, true);
    }

    public Task<FileMetadata> GetMetadataAsync(string rootId, string relativePath, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        var resolved = FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName);
        return GetMetadataCore(resolved, root.DisplayName, relativePath);
    }

    /// <summary>Volume-mode counterpart of <see cref="GetMetadataAsync"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<FileMetadata> GetVolumeMetadataAsync(string volumeAbsolutePath, string relativePath, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        return GetMetadataCore(resolved, volumeAbsolutePath, relativePath);
    }

    private static Task<FileMetadata> GetMetadataCore(string resolved, string rootDisplay, string relativePath)
    {
        if (Directory.Exists(resolved))
        {
            var dir = new DirectoryInfo(resolved);
            int itemCount;
            try
            {
                itemCount = dir.EnumerateFileSystemInfos().Count();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                itemCount = 0;
            }

            return Task.FromResult(new FileMetadata
            {
                Size = 0,
                CreatedUtc = ToUnixMs(dir.CreationTimeUtc),
                ModifiedUtc = ToUnixMs(dir.LastWriteTimeUtc),
                IsDirectory = true,
                ItemCount = itemCount,
                MimeType = null,
                ReadOnly = (dir.Attributes & FileAttributes.ReadOnly) != 0,
            });
        }

        if (File.Exists(resolved))
        {
            var file = new FileInfo(resolved);
            return Task.FromResult(new FileMetadata
            {
                Size = file.Length,
                CreatedUtc = ToUnixMs(file.CreationTimeUtc),
                ModifiedUtc = ToUnixMs(file.LastWriteTimeUtc),
                IsDirectory = false,
                ItemCount = null,
                MimeType = InferMimeType(resolved),
                ReadOnly = file.IsReadOnly,
            });
        }

        throw new FileNotFoundException($"'{relativePath}' not found in root '{rootDisplay}'.");
    }

    public Task<FileRangeRead> ReadRangeAsync(string rootId, string relativePath, long offset, int length, bool fromEnd, CancellationToken ct)
        => ReadRangeCore(ResolvePath(rootId, relativePath), GetConfiguredRoot(rootId).DisplayName, relativePath, offset, length, fromEnd, ct);

    /// <summary>Volume-mode counterpart of <see cref="ReadRangeAsync"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<FileRangeRead> ReadVolumeRangeAsync(string volumeAbsolutePath, string relativePath, long offset, int length, bool fromEnd, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        return ReadRangeCore(resolved, volumeAbsolutePath, relativePath, offset, length, fromEnd, ct);
    }

    private static async Task<FileRangeRead> ReadRangeCore(
        string resolved, string rootDisplay, string relativePath, long offset, int length, bool fromEnd, CancellationToken ct)
    {
        if (offset < 0 || length is < 1 or > FileTransferLimits.ReadRangeMaxBytes)
            throw new ArgumentOutOfRangeException(nameof(length), "The read range is out of bounds.");
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"File not found in shared root '{rootDisplay}': {relativePath}");

        // ReadWrite | Delete, NOT the Read that the transfer paths use: a preview must be able to open a log
        // another program still has open for writing, which is the whole point of live tail. Random access,
        // not SequentialScan, because a tail reads the end of the file and nothing before it.
        await using var stream = new FileStream(
            resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        var size = stream.Length;
        var start = FileReadRangeValidation.StartOffset(offset, length, fromEnd, size);
        var toRead = (int)Math.Clamp(size - start, 0, length);
        var data = new byte[toRead];
        var read = 0;
        if (toRead > 0)
        {
            stream.Position = start;
            // ReadAtLeast stops early only at end of stream, which here means the file shrank since Length
            // was read. Trim to what actually arrived rather than return zeros as if they were content.
            read = await stream.ReadAtLeastAsync(data, toRead, throwOnEndOfStream: false, ct);
        }

        return new FileRangeRead
        {
            Offset = start,
            Data = read == toRead ? data : data[..read],
            FileSize = size,
            ModifiedUtc = ToUnixMs(File.GetLastWriteTimeUtc(resolved)),
        };
    }

    public Task<string?> GetThumbnailBase64Async(string rootId, string relativePath, int maxDim, CancellationToken ct)
    {
        var root = GetConfiguredRoot(rootId);
        var resolved = FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName);
        return GetThumbnailCore(resolved, root.DisplayName, relativePath, maxDim, ct);
    }

    /// <summary>Volume-mode counterpart of <see cref="GetThumbnailBase64Async"/>. See <see cref="OpenVolumeForReadAsync"/>.</summary>
    public Task<string?> GetVolumeThumbnailBase64Async(string volumeAbsolutePath, string relativePath, int maxDim, CancellationToken ct)
    {
        var resolved = FilePathValidation.ResolveWithinRoot(volumeAbsolutePath, relativePath, volumeAbsolutePath);
        return GetThumbnailCore(resolved, volumeAbsolutePath, relativePath, maxDim, ct);
    }

    private async Task<string?> GetThumbnailCore(string resolved, string rootDisplay, string relativePath, int maxDim, CancellationToken ct)
    {
        var info = new FileInfo(resolved);
        if (!info.Exists)
            throw new FileNotFoundException($"File not found in shared root '{rootDisplay}': {relativePath}");

        var effectiveMaxDim = maxDim <= 0 ? FileTransferLimits.ThumbnailDefaultMaxDim : maxDim;
        var key = new ThumbnailCacheKey(resolved, info.LastWriteTimeUtc.Ticks, info.Length, effectiveMaxDim);
        if (_thumbnailCache.TryGetValue(key, out var cached))
            return cached.Base64;

        var base64 = await _thumbnailService.TryCreateThumbnailBase64Async(
            resolved, effectiveMaxDim, FileTransferLimits.ThumbnailMaxBytes, ct);

        // A null result is NOT cached: TryCreateThumbnailBase64Async returns null both for a file
        // that can genuinely never thumbnail (wrong extension, corrupt image) and for a transient
        // failure (locked file, cloud-placeholder not yet hydrated) - the two are indistinguishable
        // from here, and since the mtime+size key won't change once the transient condition clears,
        // a cached null would wrongly suppress every retry until the entry is evicted or the host
        // restarts. Caching only real thumbnails keeps the fix scoped to its actual target: repeat
        // encodes of a file that DID produce one, not permanently pinning a "no thumbnail" verdict.
        if (base64 is null)
            return null;

        _thumbnailCache[key] = (base64, Environment.TickCount64);
        if (_thumbnailCache.Count > ThumbnailCacheCap)
        {
            // Soft cap: evict the oldest entry rather than maintaining a strict LRU - a revisited
            // folder re-populates on demand, so an occasional extra eviction just costs one re-encode.
            var oldest = _thumbnailCache.OrderBy(static kv => kv.Value.InsertedAtMs).FirstOrDefault();
            _thumbnailCache.TryRemove(oldest.Key, out _);
        }

        return base64;
    }

    /// <summary>
    /// Collects search hits (name contains <paramref name="query"/>, case-insensitive) under
    /// <paramref name="baseDir"/>, stopping once <paramref name="cap"/> results are gathered or
    /// <paramref name="visitBudget"/> entries have been looked at. Restricted system paths are skipped and
    /// unreadable subtrees are ignored rather than aborting the whole search. Iterative, and never walks
    /// into a link, for the same reasons as <see cref="CountSubtree"/> (RemEx-ctcxv.5). Returns false
    /// when the visit budget, not the walk or the cap, ended the search.
    /// </summary>
    internal static bool SearchSubtree(
        string rootPath, string baseDir, string query, int cap, long visitBudget, List<FileSearchEntry> results, CancellationToken ct)
    {
        long visited = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(baseDir));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();

            FileSystemInfo[] children;
            try
            {
                children = pending.Pop().GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                if (results.Count >= cap)
                    return true;
                if (++visited > visitBudget)
                    return false;

                if (FilePathValidation.IsRestrictedSystemPath(child.FullName))
                    continue;

                var isDirectory = child is DirectoryInfo;
                if (child.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new FileSearchEntry
                    {
                        Name = child.Name,
                        RelativePath = ToRootRelative(rootPath, child.FullName),
                        IsDirectory = isDirectory,
                        SizeBytes = child is FileInfo fi ? fi.Length : 0,
                        ModifiedUnixMs = ToUnixMs(child.LastWriteTimeUtc),
                    });
                }

                // A link is still a hit by its own name, but it is not walked into.
                if (child is DirectoryInfo subdirectory)
                {
                    var attributes = child.Attributes;
                    var linkTarget = (attributes & FileAttributes.ReparsePoint) != 0 ? child.LinkTarget : null;
                    if (IsWalkableSearchDirectory(attributes, linkTarget))
                        pending.Push(subdirectory);
                }
            }
        }

        return true;
    }

    // OneDrive Files On-Demand folders carry ReparsePoint with no LinkTarget; only real links are skipped.
    internal static bool IsWalkableSearchDirectory(FileAttributes attributes, string? linkTarget) =>
        (attributes & FileAttributes.ReparsePoint) == 0 || linkTarget is null;

    /// <summary>Returns a forward-slash path relative to the root so both PC and Android can re-navigate it.</summary>
    private static string ToRootRelative(string rootPath, string fullPath)
    {
        var relative = Path.GetRelativePath(rootPath, fullPath);
        return relative.Replace('\\', '/');
    }

    private static long ToUnixMs(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeMilliseconds();

    private static void EnsureParentDirectory(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            Directory.CreateDirectory(parent);
    }

    private static bool PathsEqual(string a, string b)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
    }

    /// <summary>
    /// Restores normal ACL inheritance on a file that arrived by rename (Windows only, no-op elsewhere).
    /// </summary>
    /// <remarks>
    /// NTFS does not recompute inherited ACEs when a file is renamed across directories: the moved file
    /// keeps the ACEs it inherited from where it came from, still flagged as inherited but from the old
    /// parent. Staging lives machine-wide under ProgramData, so without this a file promoted into the
    /// user's Documents would arrive carrying ProgramData's ACL — the owner would get read-only access
    /// to their own received file, and every other local account would gain read access it never had
    /// under the old copy. Clearing protection with preserveInheritance:false drops the stale ACEs and
    /// lets the new parent's inheritable ACEs apply, which reproduces exactly what creating the file in
    /// place used to produce. Unix rename() preserves owner and mode and the agent already runs as the
    /// signed-in user, so there is nothing to repair there (RemEx-fq6f).
    /// </remarks>
    private void RestoreInheritedAcl(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var security = new System.Security.AccessControl.FileSecurity();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            new FileInfo(path).SetAccessControl(security);
        }
        catch (Exception ex)
        {
            // Deliberately catch-all. By this point the file is already sitting complete and correct at
            // its destination, so letting anything escape would report verified:false for a transfer
            // that actually succeeded — strictly worse than delivering it with a stale ACL. A narrower
            // filter missed the generic exceptions SetAccessControl raises for unrecognized Win32
            // errors, which is exactly the case this is here to absorb.
            _logger.LogWarning(ex, "Could not restore inherited permissions on {Path} after promotion.", path);
        }
    }

    private static bool AreSameVolume(string a, string b)
    {
        var fullA = Path.GetFullPath(a);
        var fullB = Path.GetFullPath(b);

        if (OperatingSystem.IsWindows())
        {
            return string.Equals(Path.GetPathRoot(fullA), Path.GetPathRoot(fullB), StringComparison.OrdinalIgnoreCase);
        }

        // Path.GetPathRoot returns "/" for EVERY absolute Unix path, so the comparison above would call
        // any two paths same-volume and a genuinely cross-device promotion would silently take the
        // rename branch — where .NET falls back to an internal copy that is synchronous, uncancellable
        // and not atomic. Compare mount points instead (RemEx-fq6f).
        return string.Equals(MountPointOf(fullA), MountPointOf(fullB), StringComparison.Ordinal);
    }

    /// <summary>Longest mounted filesystem root that contains <paramref name="fullPath"/>.</summary>
    private static string MountPointOf(string fullPath)
    {
        var best = "/";
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                var mount = drive.RootDirectory.FullName;
                if (mount.Length <= best.Length)
                    continue;
                var prefix = mount.EndsWith('/') ? mount : mount + '/';
                if (fullPath.StartsWith(prefix, StringComparison.Ordinal) || fullPath == mount)
                    best = mount;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable mount table: fall back to "/" for both sides, which reports same-volume and
            // therefore behaves exactly as this did before. Degrading to the old behaviour is the right
            // failure here — it still delivers the file.
        }
        return best;
    }

    private static bool IsDestinationInsideSource(string sourceDir, string destination)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normalizedSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedDest = Path.GetFullPath(destination);
        return normalizedDest.StartsWith(normalizedSource + Path.DirectorySeparatorChar, comparison)
            || normalizedDest.StartsWith(normalizedSource + Path.AltDirectorySeparatorChar, comparison);
    }

    /// <summary>Copies a tree, refusing a child collision with the code that cannot destroy anything.</summary>
    /// <remarks>
    /// INTERNAL FOR THE TESTS. When <paramref name="overwrite"/> is FALSE — the only case the
    /// collision below can fire in — the destination directory is always one this method just
    /// created, because both callers refuse an existing one first; so no fixture can stage the
    /// collision and calling it directly is the only way to pin which code it emits. With
    /// <paramref name="overwrite"/> true it CAN run onto a populated destination — that is
    /// <c>CopyAsync</c>; <c>MoveAsync</c> deletes the destination first — which is exactly what an
    /// overwriting folder copy is asked to do.
    /// </remarks>
    internal static void CopyDirectoryRecursive(string sourceDir, string destDir, bool overwrite, CancellationToken ct)
    {
        // A FILE SITTING WHERE THIS FOLDER GOES (RemEx-xty3). CreateDirectory raises a raw IOException
        // there, and a raw one is worse than it sounds: an absent errorCode sends the client's
        // FileConflictPolicy.actionsFor to an empty list, so no sheet opens, Replace is never offered
        // and the user gets a failure with nothing to act on. That is precisely what
        // FileTransferErrorCodes exists to remove, and it is the identical hole CopyAsync and
        // MoveAsync already closed at the top level — this is the nested case they do not reach.
        //
        // THE CHILD'S NAME, NOT THE FOLDER THE USER DRAGGED, for the reason the file collision below
        // gives at length: a code naming the top of the tree sends them looking at the wrong thing.
        if (File.Exists(destDir))
            throw FileConflictException.DifferentKindExists(Path.GetFileName(destDir));

        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(destDir, Path.GetFileName(file));
            if (File.Exists(target) && !overwrite)
            {
                // THE NAME IS THE CHILD'S, THE CODE IS "TAKEN" (RemEx-f448). The name was already
                // right - a code naming the folder they dragged would send the user looking at the
                // wrong thing - but the CODE said destination_exists, which the client answers with
                // a Replace button, and Replace re-answers the ORIGINAL request. Tapping it would
                // retry the whole copy with overwrite onto the folder the user was copying, so a
                // stray file appearing inside a fresh tree could destroy the tree it collided with.
                //
                // WHY "TAKEN" IS ALWAYS THE TRUTH HERE, not merely the safe answer: this throw is
                // guarded by !overwrite, and reaching this recursion with overwrite false requires
                // the destination directory NOT to have existed at the pre-check - both callers
                // refuse an existing directory in that case. So destDir was created by the
                // CreateDirectory above, and anything already sitting at a child path got there
                // after we made the folder.
                //
                // "SO IT IS ALWAYS A RACE" WAS TOO STRONG, and review built the counterexample. It
                // is a race only where both filesystems agree on what makes two names the same, and
                // they do not always. The cross-volume caller straddles two filesystems by
                // definition, and copy reaches the same thing wherever a shared root spans a mount
                // point - it makes no volume check at all. So a source holding "README.md" and
                // "readme.md" - legal on ext4 - lands on a
                // case-INSENSITIVE destination where the second collides with the first, every time,
                // with nobody racing. The same class of mount recorded on Occupied above
                // (RemEx-2knx). "Taken" is still the honest code there, because the name genuinely
                // is taken and Replace would still be a data-loss button - keep-both simply cannot
                // converge, so the client's round cap ends it as an ordinary failure.
                //
                // IN THE RACING CASE, asking again genuinely resolves it: keep-both re-lists, picks
                // a new name for the FOLDER, and the child lands inside it. In the folding case above
                // it cannot, and the client's round cap ends it instead. The body text says "trying again will
                // pick a different name", which is true of the folder rather than of this file - a
                // child-aware string is the improvement if that ever reads wrong, not a different
                // action set.
                throw FileConflictException.ResolvedNameTaken(Path.GetFileName(target));
            }

            // AND A DIRECTORY SITTING WHERE THIS FILE GOES — the mirror of the case above, and the
            // one File.Copy answers with a raw UnauthorizedAccessException or IOException depending
            // on the platform. Checked even when overwrite is true, because overwrite means "replace
            // the file that is there" and there is no file there to replace: File.Copy cannot
            // overwrite a directory on any platform, so letting it through only changes which
            // uncoded exception the user cannot act on.
            if (Directory.Exists(target))
                throw FileConflictException.DifferentKindExists(Path.GetFileName(target));

            File.Copy(file, target, overwrite);
        }

        foreach (var sub in Directory.EnumerateDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)), overwrite, ct);
        }
    }

    /// <summary>
    /// Best-effort MIME type from the file extension for <see cref="FileMetadata.MimeType"/>. Covers common
    /// document/image/media/archive types; returns null for unknown extensions (the client shows a generic
    /// icon). Intentionally a small static table — no <c>System.Web</c>/registry lookups needed on the host.
    /// </summary>
    private static string? InferMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".txt" or ".log" or ".ini" or ".cfg" or ".md" => "text/plain",
        ".csv" => "text/csv",
        ".html" or ".htm" => "text/html",
        ".xml" => "application/xml",
        ".json" => "application/json",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".7z" => "application/x-7z-compressed",
        ".rar" => "application/vnd.rar",
        ".gz" or ".tgz" => "application/gzip",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".heic" => "image/heic",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".flac" => "audio/flac",
        ".ogg" => "audio/ogg",
        ".mp4" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".mov" => "video/quicktime",
        ".avi" => "video/x-msvideo",
        ".webm" => "video/webm",
        ".exe" => "application/vnd.microsoft.portable-executable",
        _ => null,
    };

    private static IReadOnlyList<FileSharedRoot> MapToSharedRoots(IReadOnlyList<ConfiguredRoot> roots)
        => roots.Select(r => new FileSharedRoot
        {
            RootId = r.RootId,
            DisplayName = r.DisplayName,
            IsWritable = r.IsWritable,
            CanRename = r.CanRename,
            CanMove = r.CanMove,
            CanDelete = r.CanDelete,
            CanRemoveRoot = r.CanRemoveRoot,
        }).ToList();

    private ConfiguredRoot GetConfiguredRoot(string rootId)
    {
        var root = LoadConfiguredRoots().FirstOrDefault(candidate => candidate.RootId == rootId);
        if (root is null)
            throw new UnauthorizedAccessException($"Unknown shared root '{rootId}'.");

        return root;
    }

    // Browse/transfer/delete/rename/hash resolve through the SAME shared validator as copy/move/search/
    // metadata/thumbnail, so the root-escape guard and the full restricted-system-path denylist
    // (/proc, /sys, /dev, /run, /boot/efi) are enforced uniformly rather than via a narrower local copy.
    private string ResolvePath(string rootId, string relativePath)
    {
        var root = GetConfiguredRoot(rootId);
        return FilePathValidation.ResolveWithinRoot(root.AbsolutePath, relativePath, root.DisplayName);
    }

    // "", "/", ".", "./" and "sub/.." all resolve to the root itself, which no mutation may target.
    private static string RefuseRootItself(string resolved, ConfiguredRoot root, string? relativePath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // TrimEndingDirectorySeparator keeps a drive root's "Z:\" intact, unlike TrimEnd.
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(resolved),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.AbsolutePath)),
                comparison))
        {
            throw new UnauthorizedAccessException(
                $"Access denied: '{relativePath}' is shared root '{root.DisplayName}' itself.");
        }

        return resolved;
    }

    private IReadOnlyList<ConfiguredRoot> LoadConfiguredRoots()
    {
        if (!File.Exists(_configPath))
        {
            var defaults = CreateDefaultRoots();
            SaveConfiguredRoots(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(_configPath);
            var roots = JsonSerializer.Deserialize<List<ConfiguredRoot>>(json, JsonOptions);
            if (roots is not null)
                return roots
                    .Where(root => !string.IsNullOrWhiteSpace(root.AbsolutePath))
                    .Where(root => Directory.Exists(root.AbsolutePath))
                    .Select(root => root with { AbsolutePath = Path.GetFullPath(root.AbsolutePath) })
                    .ToList();
        }
        catch (Exception ex)
        {
            // Do not rethrow — empty/default roots is a recoverable state.
            // Log so operators can diagnose configuration corruption or permission issues.
            _logger.LogError(ex,
                "Failed to load configured file-transfer roots from {Path}. " +
                "Falling back to defaults.", _configPath);
        }

        var fallbackRoots = CreateDefaultRoots();
        SaveConfiguredRoots(fallbackRoots);
        return fallbackRoots;
    }

    private void SaveConfiguredRoots(IReadOnlyList<ConfiguredRoot> roots)
    {
        var json = JsonSerializer.Serialize(roots, JsonOptions);
        // Staged, not written over the live file (RemEx-fqzp).
        RemexDataPaths.WriteAllTextAtomic(_configPath, json);
    }

    /// <summary>
    /// Where a well-known folder ACTUALLY is, falling back to the conventional name (RemEx-ocl9).
    /// </summary>
    /// <remarks>
    /// <para>
    /// **THESE FOLDERS MOVE, AND ON A LOT OF MACHINES THEY HAVE.** Composing them as
    /// <c>home/Pictures</c> is right only where nothing redirected them. OneDrive's Known Folder Move
    /// - the ordinary consumer setup on Windows - relocates Desktop, Documents and Pictures into
    /// <c>OneDrive\</c>, and every localised Linux desktop resolves XDG to <c>~/Bilder</c>,
    /// <c>~/Images</c> or <c>~/Imagenes</c>. In both cases the composed path either does not exist,
    /// so the candidate is silently dropped and the user gets NO Pictures root at all, or it is a
    /// leftover empty directory and the root points somewhere with nothing in it.
    /// </para>
    /// <para>
    /// The rest of this process already knew: the screenshot folder resolves
    /// <c>SpecialFolder.MyPictures</c>, so the two halves disagreed about where Pictures is.
    /// </para>
    /// <para>
    /// FALLS BACK RATHER THAN TRUSTING THE API BLINDLY. <c>GetFolderPath</c> returns an empty string
    /// when it cannot resolve - a stripped profile, or HOME unset under an XDG autostart - and an
    /// empty path here would produce a RELATIVE root, which is a far worse failure than a missing
    /// one. Downloads is deliberately not in this list: it has no SpecialFolder at all.
    /// </para>
    /// </remarks>
    internal static string SpecialFolderOrDefault(Environment.SpecialFolder folder, string home, string conventionalName) =>
        OrConventional(Environment.GetFolderPath(folder), home, conventionalName);

    /// <summary>The decision on its own, so the empty case can be tested without faking the platform.</summary>
    /// <remarks>
    /// Split out because the empty case cannot be provoked through <c>GetFolderPath</c>: a VALID
    /// folder that cannot be resolved returns "", but an invalid one throws, so there is no enum value
    /// a test can pass to reach the branch. Testing the rule directly is the only way to cover the
    /// path that matters - an empty answer becoming a relative root.
    /// </remarks>
    internal static string OrConventional(string? resolved, string home, string conventionalName) =>
        string.IsNullOrEmpty(resolved) ? Path.Combine(home, conventionalName) : resolved;

    private static List<ConfiguredRoot> CreateDefaultRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var transfers = Path.Combine(home, "RemEx Transfers");
        Directory.CreateDirectory(transfers);

        var candidates = new List<ConfiguredRoot>
        {
            new()
            {
                RootId = "transfers",
                DisplayName = "RemEx Transfers",
                AbsolutePath = transfers,
                IsWritable = true,
                CanRename = true,
                CanMove = true,
                CanDelete = true,
                CanRemoveRoot = false,
            },
            new()
            {
                RootId = "downloads",
                DisplayName = "Downloads",
                AbsolutePath = Path.Combine(home, "Downloads"),
                IsWritable = false,
                CanRemoveRoot = true,
            },
            new()
            {
                RootId = "desktop",
                DisplayName = "Desktop",
                AbsolutePath = SpecialFolderOrDefault(Environment.SpecialFolder.DesktopDirectory, home, "Desktop"),
                IsWritable = false,
                CanRemoveRoot = true,
            },
            new()
            {
                RootId = "documents",
                DisplayName = "Documents",
                AbsolutePath = SpecialFolderOrDefault(Environment.SpecialFolder.MyDocuments, home, "Documents"),
                IsWritable = false,
                CanRemoveRoot = true,
            },
            new()
            {
                RootId = "pictures",
                DisplayName = "Pictures",
                AbsolutePath = SpecialFolderOrDefault(Environment.SpecialFolder.MyPictures, home, "Pictures"),
                IsWritable = false,
                CanRemoveRoot = true,
            },
        };

        return candidates
            .Where(root => Directory.Exists(root.AbsolutePath))
            .Select(root => root with { AbsolutePath = Path.GetFullPath(root.AbsolutePath) })
            .ToList();
    }
}
