using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// A folder upload walks the local tree once, off the UI thread, and stops as soon as the folder is known to be too
/// large (RemEx-ctcxv.9).
/// </summary>
public sealed class FolderUploadScanTests : IDisposable
{
    private readonly string _disk = Directory.CreateTempSubdirectory("remex-folder-scan-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_disk, recursive: true); } catch (IOException) { }
    }

    private void AddFile(string relative)
    {
        var path = Path.Combine(_disk, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    [Fact]
    public void AnOversizeFolder_StopsOneFilePastTheCap()
    {
        for (var i = 0; i < 10; i++)
            AddFile(Path.Combine($"d{i % 3}", $"f{i}.txt"));

        var scan = FileTransferViewModel.ScanLocalFolderTree(_disk, maxFiles: 3);

        scan.TooLarge.Should().BeTrue();
        scan.Files.Should().HaveCount(4);
    }

    [Fact]
    public void AFolderUnderTheCap_ListsEveryFileAndEveryFolder_IncludingEmptyOnes()
    {
        AddFile("a.txt");
        AddFile(Path.Combine("sub", "b.txt"));
        Directory.CreateDirectory(Path.Combine(_disk, "empty"));

        var scan = FileTransferViewModel.ScanLocalFolderTree(_disk, maxFiles: 3);

        scan.TooLarge.Should().BeFalse();
        scan.Files.Select(f => Path.GetRelativePath(_disk, f)).Should().BeEquivalentTo(["a.txt", Path.Combine("sub", "b.txt")]);
        scan.Directories.Select(d => Path.GetRelativePath(_disk, d)).Should().BeEquivalentTo(["sub", "empty"]);
    }

    [Fact]
    public async Task TheWalk_DoesNotRunOnTheCallersThread()
    {
        using var vm = new FileTransferViewModel(new ConnectionViewModel(), transferQueue: new FileTransferQueue(post: null));
        vm.PostToUi = work => work();
        vm.SelectedRemoteRoot = new FileSharedRoot { RootId = "docs", DisplayName = "Documents", IsWritable = true };

        var callerThread = Environment.CurrentManagedThreadId;
        var insideCall = false;
        var ranInline = false;
        vm.ScanLocalFolder = _ =>
        {
            ranInline = insideCall && Environment.CurrentManagedThreadId == callerThread;
            return new FileTransferViewModel.LocalFolderScan([], [], TooLarge: true);
        };

        insideCall = true;
        var upload = vm.EnqueueFolderUploadAsync(_disk);
        insideCall = false;
        await upload;

        ranInline.Should().BeFalse("walking a big folder on the UI thread freezes the window");
        vm.StatusText.Should().Be(LocalizationService.Instance["FileTransfer_FolderTooLarge"]);
    }
}
