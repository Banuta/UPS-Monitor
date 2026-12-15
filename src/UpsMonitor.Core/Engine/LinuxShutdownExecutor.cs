using System.Diagnostics;

namespace UpsMonitor.Core.Engine;

/// <summary>Turns a Linux PC off through systemd (Ubuntu, Debian), with the classic shutdown command as fallback.</summary>
public sealed class LinuxShutdownExecutor : IShutdownExecutor
{
    public Task ExecuteAsync(ShutdownAction action, bool forceCloseApplications, string reason)
    {
        Broadcast($"UPS Monitor: {reason}");
        var verb = action == ShutdownAction.Hibernate ? "hibernate" : "poweroff";
        if (Run("systemctl", verb)) return Task.CompletedTask;
        if (action == ShutdownAction.Hibernate && Run("systemctl", "poweroff")) return Task.CompletedTask;
        Run("shutdown", "-h", "now", $"UPS Monitor: {reason}");
        return Task.CompletedTask;
    }

    /// <summary>Message to every terminal of the machine (wall), as Linux administrators expect before a shutdown.</summary>
    public static void Broadcast(string message) => Run("wall", message);

    private static bool Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(15000)) return true;   // still shutting down
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
