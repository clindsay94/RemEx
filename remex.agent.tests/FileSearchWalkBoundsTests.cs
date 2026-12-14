using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.FileTransfer;
using Remex.Core.Models;

namespace Remex.Agent.Tests;

/// <summary>
/// A file search walks the shared root on the elevated host, so it gets the same bounds as the manifest
/// walk and CountSubtree beside it: links are not walked into, and the walk stops at a visit budget
/// (RemEx-ctcxv.5).
/// </summary>
public sealed class FileSearchWalkBoundsTests : IDisposable
{
    private const string RootId = "search-root";

    private readonly string _base = Directory.CreateTempSubdirectory("remex-search-").FullName;

    // A recursive delete removes a link without following it.
    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task ADirectoryLinkBackToItsOwnParent_IsReportedByName_ButNeverWalkedInto()
    {
        var inner = Directory.CreateDirectory(Path.Combine(_base, "a")).FullName;
        await File.WriteAllTextAsync(Path.Combine(inner, "file-x.txt"), "x");
        CreateDirectoryLink(Path.Combine(inner, "loop"), _base);

        var service = NewService();

        var hits = await service.SearchAsync(RootId, "", "file-x", 0, default);
        Assert.Equal("a/file-x.txt", Assert.Single(hits).RelativePath);

        var link = Assert.Single(await service.SearchAsync(RootId, "", "loop", 0, default));
        Assert.Equal("a/loop", link.RelativePath);
    }

    [Fact]
    public async Task TheWalkStopsAtItsVisitBudget()
    {
        var deep = Directory.CreateDirectory(Path.Combine(_base, "deep")).FullName;
        await File.WriteAllTextAsync(Path.Combine(deep, "target.txt"), "t");
        for (var i = 0; i < 50; i++)
            await File.WriteAllTextAsync(Path.Combine(_base, $"f{i:D2}.bin"), "");

        var results = new List<FileSearchEntry>();
        Assert.False(FileTransferService.SearchSubtree(_base, _base, "target", cap: 200, visitBudget: 10, results, default));

        Assert.Empty(results);

        // The same walk with room to finish does find it, so the empty result above is the budget.
        Assert.True(FileTransferService.SearchSubtree(_base, _base, "target", cap: 200, visitBudget: 1000, results, default));
        Assert.Single(results);
    }

    // OneDrive Files On-Demand folders are reparse points with no link target and must still be walked.
    [Theory]
    [InlineData(FileAttributes.Directory, null, true)]
    [InlineData(FileAttributes.Directory, "C:\\elsewhere", true)]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint, null, true)]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint, "C:\\elsewhere", false)]
    public void OnlyARealLinkIsNotWalkedInto(FileAttributes attributes, string? linkTarget, bool walkable)
    {
        Assert.Equal(walkable, FileTransferService.IsWalkableSearchDirectory(attributes, linkTarget));
    }

    private FileTransferService NewService()
    {
        var service = new FileTransferService(
            NullLogger<FileTransferService>.Instance, Path.Combine(_base, "roots.json"));
        service.SeedRootsForTests([(RootId, "Search", _base, true, true, true, true, true)]);
        return service;
    }

    // A junction on Windows, the common real-world loop and creatable without the symlink privilege.
    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        mklink.WaitForExit();
        Assert.True(mklink.ExitCode == 0 && Directory.Exists(link), "could not create the test junction");
    }
}
