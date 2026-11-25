using System.Diagnostics;

namespace UpsMonitor.Core.Engine;

/// <summary>Turns the PC off using the built-in shutdown.exe.</summary>
public sealed class WindowsShutdownExecutor : IShutdownExecutor
{
    public Task ExecuteAsync(ShutdownAction action, bool forceCloseApplications, string reason)
    {
        var comment = ("UPS Monitor: " + reason).Replace("\"", "'");
        if (comment.Length > 500) comment = comment[..500];

        var args = action switch
        {
            ShutdownAction.Hibernate => "/h",
            _ => $"/s /t 0 /d u:6:12 /c \"{comment}\"" + (forceCloseApplications ? " /f" : ""),
        };
        if (action == ShutdownAction.Hibernate && forceCloseApplications) args += " /f";

        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi);
        return Task.CompletedTask;
    }
}
