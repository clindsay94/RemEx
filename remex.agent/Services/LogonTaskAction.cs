namespace Remex.Agent.Services;

/// <summary>
/// What the "RemEx" logon task runs to start the host. <c>scripts/autostart-remex.ps1</c>
/// (<c>New-RemExTaskAction</c>) applies the same rule; change both together.
/// </summary>
internal readonly record struct LogonTaskAction(string Command, string Arguments)
{
    private const string HostArguments = "--minimized";

    /// <summary>
    /// Picks the task action for <paramref name="exePath"/>. A host signed with
    /// <c>uiAccess="true"</c> (scripts/sign-uiaccess.ps1) is started through rundll32.
    /// </summary>
    public static LogonTaskAction For(string exePath, bool requestsUiAccess, string systemDirectory)
    {
        if (!requestsUiAccess) return new LogonTaskAction(exePath, HostArguments);

        // Windows refuses CreateProcess on a uiAccess exe (error 740) even from an elevated caller,
        // and Task Scheduler starts actions that way. rundll32 goes through ShellExecute (RemEx-zd0cu).
        return new LogonTaskAction(
            Path.Combine(systemDirectory, "rundll32.exe"),
            $"shell32.dll,ShellExec_RunDLL \"{exePath}\" {HostArguments}");
    }

    /// <summary>True when the exe's embedded manifest asks for <c>uiAccess="true"</c>.</summary>
    public static bool RequestsUiAccess(ReadOnlySpan<byte> exeImage) =>
        exeImage.IndexOf("uiAccess=\"true\""u8) >= 0;

    /// <summary>Reads <paramref name="exePath"/> and checks its manifest. Unreadable counts as no.</summary>
    public static bool RequestsUiAccess(string exePath)
    {
        try
        {
            return RequestsUiAccess(File.ReadAllBytes(exePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
