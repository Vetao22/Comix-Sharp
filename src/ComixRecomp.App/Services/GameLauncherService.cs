using System.Diagnostics;
using ComixRecomp.Runtime;

namespace ComixRecomp.App.Services;

public sealed class GameLauncherService
{
    public async Task<int> LaunchAsync(GameLaunchOptions options)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath unavailable.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string entry = typeof(GameLauncherService).Assembly.Location;
            psi.ArgumentList.Add(entry);
        }
        foreach (string a in options.ToArgs())
            psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the game process.");
        await proc.WaitForExitAsync();
        return proc.ExitCode;
    }
}
