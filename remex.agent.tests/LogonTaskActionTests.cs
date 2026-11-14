using System.Text;
using System.Xml.Linq;
using Remex.Agent.Services;

namespace Remex.Agent.Tests;

public class LogonTaskActionTests
{
    private const string Exe = @"C:\Program Files\RemEx\Remex.Agent.exe";
    private const string System32 = @"C:\Windows\System32";

    [Fact]
    public void PlainHost_IsStartedDirectly()
    {
        var action = LogonTaskAction.For(Exe, requestsUiAccess: false, System32);

        Assert.Equal(Exe, action.Command);
        Assert.Equal("--minimized", action.Arguments);
    }

    [Fact]
    public void UiAccessHost_IsStartedThroughShellExecute()
    {
        var action = LogonTaskAction.For(Exe, requestsUiAccess: true, System32);

        Assert.Equal(Path.Combine(System32, "rundll32.exe"), action.Command);
        Assert.Equal($"shell32.dll,ShellExec_RunDLL \"{Exe}\" --minimized", action.Arguments);
    }

    [Theory]
    [InlineData("<requestedExecutionLevel level=\"requireAdministrator\" uiAccess=\"true\" />", true)]
    [InlineData("<requestedExecutionLevel level=\"requireAdministrator\" uiAccess=\"false\" />", false)]
    [InlineData("<requestedExecutionLevel level=\"requireAdministrator\" />", false)]
    public void RequestsUiAccess_ReadsTheEmbeddedManifest(string manifest, bool expected)
    {
        var image = Encoding.UTF8.GetBytes("MZ\0\0binary" + manifest + "\0more");

        Assert.Equal(expected, LogonTaskAction.RequestsUiAccess(image));
    }

    [Fact]
    public void RequestsUiAccess_MissingFile_IsFalse()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");

        Assert.False(LogonTaskAction.RequestsUiAccess(missing));
    }

    [Fact]
    public void TaskXml_CarriesTheQuotedHostPathThroughEscaping()
    {
        var action = LogonTaskAction.For(Exe, requestsUiAccess: true, System32);

        var xml = StartupRegistrationService.BuildLogonTaskXml(action, @"PC\User");

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var exec = XDocument.Parse(xml.TrimStart()).Descendants(ns + "Exec").Single();
        Assert.Equal(action.Command, exec.Element(ns + "Command")!.Value);
        Assert.Equal(action.Arguments, exec.Element(ns + "Arguments")!.Value);
    }
}
