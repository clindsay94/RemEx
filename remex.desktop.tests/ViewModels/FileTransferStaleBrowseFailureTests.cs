using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// The browse error replaces the Files listing, so a failure that arrives for a request the user has
/// since moved on from (another source, or another folder) must not reach it (RemEx-a17sh.4).
/// </summary>
public sealed class FileTransferStaleBrowseFailureTests
{
    private const string PhoneId = "phone-a";

    private static readonly FileSharedRoot PhoneRoot = new()
    {
        RootId = "content://tree/DCIM",
        DisplayName = "DCIM",
        IsWritable = true,
    };

    private sealed class FakePhoneAccess : IPhoneFileAccess
    {
        public FakePhoneConnection? Last { get; private set; }
        public bool HoldRoots { get; init; }
        public bool HoldFirstBrowse { get; init; }

        public event Action? AvailabilityChanged { add { } remove { } }

        public IReadOnlyList<PhoneFileSource> AvailablePhones() => [new(PhoneId, "Pixel 9")];

        public IPhoneFileConnection Open(string clientId) => Last = new FakePhoneConnection(clientId, this);
    }

    /// <summary>Answers at once, except for the request a test holds open and later fails.</summary>
    private sealed class FakePhoneConnection(string clientId, FakePhoneAccess owner) : IPhoneFileConnection
    {
        private int _browses;

        public ConcurrentQueue<string> SentTypes { get; } = new();
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ClientId { get; } = clientId;
        public bool IsConnected => true;

        public event Action<RemexMessage>? FileTransferMessageReceived;
        public event Action? Disconnected { add { } remove { } }

        public Task SendAsync(RemexMessage message)
        {
            SentTypes.Enqueue(message.Type);
            if (message.Type == MessageTypes.FileRootsRequest)
            {
                if (owner.HoldRoots)
                    return Held.Task;
                FileTransferMessageReceived?.Invoke(new RemexMessage
                {
                    Type = MessageTypes.FileRootsResponse,
                    FileRootsResponse = new FileRootsResponse
                    {
                        Roots = [PhoneRoot],
                        FileCapabilities = new FileCapabilities { Protocol = 3, Binary = true, Ops = [] },
                    },
                });
            }
            else if (message.Type == MessageTypes.FileBrowseRequest)
            {
                if (owner.HoldFirstBrowse && _browses++ == 0)
                    return Held.Task;
                FileTransferMessageReceived?.Invoke(new RemexMessage
                {
                    Type = MessageTypes.FileBrowseResponse,
                    FileBrowseResponse = new FileBrowseResponse
                    {
                        RequestId = message.FileBrowseRequest!.RequestId,
                        Entries = [new FileEntry { Name = "IMG_1.jpg", IsDirectory = false, SizeBytes = 5 }],
                    },
                });
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private static FileTransferViewModel NewViewModel(FakePhoneAccess access)
    {
        var vm = new FileTransferViewModel(
            new ConnectionViewModel(),
            transferQueue: new FileTransferQueue(post: null),
            phoneAccess: () => access,
            phoneTransfers: () => null);
        vm.PostToUi = work => work();
        return vm;
    }

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
            await Task.Delay(10);

        condition().Should().BeTrue(because);
    }

    private static async Task SettleAsync(FileTransferViewModel vm)
    {
        // Nothing observable changes when a stale failure is ignored, so give it the time it would take to land.
        for (var attempt = 0; attempt < 30 && !vm.HasBrowseError; attempt++)
            await Task.Delay(10);
    }

    [Fact]
    public async Task APhoneBrowseThatFailsAfterSwitchingToThisPc_DoesNotShowAnError()
    {
        var access = new FakePhoneAccess { HoldFirstBrowse = true };
        using var vm = NewViewModel(access);

        vm.SelectedSource = vm.Sources.Single(s => s.ClientId == PhoneId);
        await WaitForAsync(() => access.Last?.SentTypes.Contains(MessageTypes.FileBrowseRequest) == true,
            "the phone's folder should be asked for");
        var phone = access.Last!;

        vm.SelectedSource = vm.Sources.Single(s => s.IsThisPc);
        phone.Held.SetException(new IOException("relay timed out"));
        await SettleAsync(vm);

        vm.IsPhoneSource.Should().BeFalse();
        vm.HasBrowseError.Should().BeFalse("the failure belongs to a source the user has left");
    }

    [Fact]
    public async Task APhoneRootsListingThatFailsAfterSwitchingToThisPc_DoesNotShowAnError()
    {
        var access = new FakePhoneAccess { HoldRoots = true };
        using var vm = NewViewModel(access);

        vm.SelectedSource = vm.Sources.Single(s => s.ClientId == PhoneId);
        await WaitForAsync(() => access.Last?.SentTypes.Contains(MessageTypes.FileRootsRequest) == true,
            "the phone's shared folders should be asked for");
        var phone = access.Last!;

        vm.SelectedSource = vm.Sources.Single(s => s.IsThisPc);
        phone.Held.SetException(new IOException("relay timed out"));
        await WaitForAsync(() => !vm.IsLoading, "the abandoned roots request should finish");

        vm.HasBrowseError.Should().BeFalse("the failure belongs to a source the user has left");
    }

    [Fact]
    public async Task AnEarlierFolderThatFailsAfterANewerOneListed_KeepsTheNewerListing()
    {
        var access = new FakePhoneAccess { HoldFirstBrowse = true };
        using var vm = NewViewModel(access);

        vm.SelectedSource = vm.Sources.Single(s => s.ClientId == PhoneId);
        await WaitForAsync(() => access.Last?.SentTypes.Contains(MessageTypes.FileBrowseRequest) == true,
            "the first folder should be asked for");

        vm.RemotePath = "/Camera";
        await vm.BrowseRemoteCommand.ExecuteAsync(null);
        vm.RemoteEntries.Select(e => e.Name).Should().Contain("IMG_1.jpg");

        access.Last!.Held.SetException(new IOException("relay timed out"));
        await SettleAsync(vm);

        vm.HasBrowseError.Should().BeFalse("the failure was for a folder the user has moved on from");
        vm.ShowListing.Should().BeTrue();
        vm.RemoteEntries.Select(e => e.Name).Should().Contain("IMG_1.jpg");
    }
}
