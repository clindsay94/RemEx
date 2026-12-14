using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.Services.FileTransfer;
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

    [Fact]
    public async Task OpeningAnotherFolderDuringTheWalk_DoesNotMoveTheUpload()
    {
        var access = new PhoneAccess();
        var transfers = new PhoneTransfers();
        using var vm = new FileTransferViewModel(
            new ConnectionViewModel(),
            transferQueue: new FileTransferQueue(post: null),
            phoneAccess: () => access,
            phoneTransfers: () => transfers);
        vm.PostToUi = work => work();
        vm.SelectedSource = vm.Sources.Single(s => s.ClientId == PhoneId);
        await WaitForAsync(() => vm.SelectedRemoteRoot is not null && !vm.IsLoading, "the phone's roots should load");
        vm.RemotePath = "/Camera";

        var folder = Directory.CreateDirectory(Path.Combine(_disk, "Trip"));
        File.WriteAllText(Path.Combine(folder.FullName, "a.txt"), "a");
        vm.ScanLocalFolder = path =>
        {
            var scan = FileTransferViewModel.ScanLocalFolderTree(path, maxFiles: 100);
            vm.RemotePath = "/Elsewhere";
            return scan;
        };

        await vm.EnqueueFolderUploadAsync(folder.FullName);

        await WaitForAsync(() => transfers.Uploads.Count == 1, "the file should be handed to the host");
        access.Last!.ManageRequests.Select(r => (r.Operation, r.RelativePath, r.NewName))
            .Should().Equal((FileManageOperations.Mkdir, "Camera", "Trip"));
        transfers.Uploads.Single().RemoteDirectory.Should().Be("Camera/Trip");
    }

    private const string PhoneId = "phone-a";

    private static readonly FileSharedRoot PhoneRoot = new()
    {
        RootId = "content://tree/DCIM",
        DisplayName = "DCIM",
        IsWritable = true,
    };

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
            await Task.Delay(10);

        condition().Should().BeTrue(because);
    }

    private sealed class PhoneAccess : IPhoneFileAccess
    {
        public PhoneConnection? Last { get; private set; }

        public event Action? AvailabilityChanged { add { } remove { } }

        public IReadOnlyList<PhoneFileSource> AvailablePhones() => [new(PhoneId, "Pixel 9")];

        public IPhoneFileConnection Open(string clientId) => Last = new PhoneConnection(clientId);
    }

    /// <summary>A phone that lets the PC change files and accepts every mkdir.</summary>
    private sealed class PhoneConnection(string clientId) : IPhoneFileConnection
    {
        public ConcurrentQueue<FileManageRequest> ManageRequests { get; } = new();
        public string ClientId { get; } = clientId;
        public bool IsConnected => true;

        public event Action<RemexMessage>? FileTransferMessageReceived;
        public event Action? Disconnected { add { } remove { } }

        public Task SendAsync(RemexMessage message)
        {
            RemexMessage? reply = message.Type switch
            {
                MessageTypes.FileRootsRequest => new RemexMessage
                {
                    Type = MessageTypes.FileRootsResponse,
                    FileRootsResponse = new FileRootsResponse
                    {
                        Roots = [PhoneRoot],
                        FileCapabilities = new FileCapabilities
                        {
                            Protocol = 3,
                            Binary = true,
                            Ops = ["mkdir"],
                            PcChanges = true,
                        },
                    },
                },
                MessageTypes.FileBrowseRequest => new RemexMessage
                {
                    Type = MessageTypes.FileBrowseResponse,
                    FileBrowseResponse = new FileBrowseResponse { RequestId = message.FileBrowseRequest!.RequestId, Entries = [] },
                },
                MessageTypes.FileVolumesRequest => new RemexMessage
                {
                    Type = MessageTypes.FileVolumesResponse,
                    FileVolumesResponse = new FileVolumesResponse { RequestId = message.FileVolumesRequest!.RequestId, Volumes = [] },
                },
                MessageTypes.FileManageRequest => Accept(message.FileManageRequest!),
                _ => null,
            };

            if (reply is not null)
                FileTransferMessageReceived?.Invoke(reply);
            return Task.CompletedTask;
        }

        private RemexMessage Accept(FileManageRequest request)
        {
            ManageRequests.Enqueue(request);
            return new RemexMessage
            {
                Type = MessageTypes.FileManageResponse,
                FileManageResponse = new FileManageResponse { RequestId = request.RequestId, Success = true },
            };
        }

        public void Dispose() { }
    }

    private sealed class PhoneTransfers : IPhoneFileTransfers
    {
        public ConcurrentQueue<(string Local, string RemoteDirectory)> Uploads { get; } = new();

        public Task DownloadAsync(string clientId, string rootId, string remoteRelativePath, string localPath,
            IProgress<TransferProgress>? progress, CancellationToken ct) => Task.CompletedTask;

        public Task UploadAsync(string clientId, string localPath, string rootId, string remoteDirectory,
            IProgress<TransferProgress>? progress, CancellationToken ct)
        {
            Uploads.Enqueue((localPath, remoteDirectory));
            return Task.CompletedTask;
        }
    }
}
