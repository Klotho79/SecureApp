using System.Diagnostics;
using System.IO.Compression;
using SecureApp.Domain.Interfaces.Services;

namespace SecureApp.Presentation.Infrastructure;

/// <inheritdoc cref="INativeAppInstaller"/>
/// <remarks>
/// Windows implementation (2026-10-12) — the portable build has no OS-level "install" flow to hand
/// off to the way Android's ACTION_VIEW package installer does; <paramref name="localFilePath"/> here
/// is <c>secureapp-windows-portable.zip</c>, already downloaded by <c>IUpdateService</c>, and this
/// must extract it over the files the RUNNING .exe is itself loaded from
/// (<see cref="AppContext.BaseDirectory"/>) — which Windows refuses to overwrite while they're in use.
///
/// Worked around the same way <c>Profiles.ActiveProfile.Restart</c> already relaunches this app after
/// a profile switch (<c>Process.Start</c> + <c>Environment.Exit(0)</c>), just with a short-lived
/// PowerShell helper in between that waits for THIS process to actually exit (by PID, not merely
/// "launched") before copying anything, same self-fetching-script spirit as
/// <c>relay/ops/new-pc-onboarding.ps1</c>. The zip is flat (no wrapping top-level folder — confirmed
/// against that same onboarding script's own <c>Expand-Archive</c> call), so a plain recursive copy
/// of its extracted contents over the install directory is enough; nothing here needs to know what's
/// actually inside it.
/// </remarks>
public sealed class NativeAppInstaller : INativeAppInstaller
{
    private static string UpdateLogDirectory => Profiles.ActiveProfile.BaseDirectory;
    private static string UpdateLogPath => Path.Combine(UpdateLogDirectory, "update.log");
    private static string UpdateFailedPath => Path.Combine(UpdateLogDirectory, "update-failed.txt");

    /// <summary>
    /// Called once per start: if the previous update helper could not copy the new files, reports it (relay diagnostics) and
    /// clears the marker; otherwise just notes that an update ran. Best-effort, never throws.
    /// </summary>
    public static void ReportPreviousUpdateResult()
    {
        try
        {
            if (File.Exists(UpdateFailedPath))
            {
                var reason = File.ReadAllText(UpdateFailedPath).Trim();
                var tail = File.Exists(UpdateLogPath) ? string.Join(" | ", File.ReadLines(UpdateLogPath).TakeLast(8)) : string.Empty;
                AppLog.Error(nameof(NativeAppInstaller), $"previous Windows update could not copy its files: {reason} — helper log: {tail}");
                File.Delete(UpdateFailedPath);
            }
            else if (File.Exists(UpdateLogPath))
            {
                AppLog.Event("update.windows-helper-ok");
            }

            if (File.Exists(UpdateLogPath)) File.Delete(UpdateLogPath);
        }
        catch
        {
            // diagnostics only
        }
    }

    public void InstallApk(string localFilePath)
    {
        var installDir = AppContext.BaseDirectory.TrimEnd('\\');
        var stagingDir = Path.Combine(Path.GetTempPath(), "SecureAppUpdate-" + Guid.NewGuid().ToString("N"));
        ZipFile.ExtractToDirectory(localFilePath, stagingDir);

        var exePath = Environment.ProcessPath ?? Path.Combine(installDir, "SecureApp.Presentation.exe");
        var scriptPath = Path.Combine(Path.GetTempPath(), "secureapp-update-" + Guid.NewGuid().ToString("N") + ".ps1");
        var pid = Environment.ProcessId;

        // Every path is already a resolved local path (TEMP/install dir), never user input — the
        // single quotes below are only to survive a space in the install dir (the default is
        // "C:\SecureApp", but relay/ops/new-pc-onboarding.ps1's own -InstallDir can be anything).
        // A literal ' inside a single-quoted PowerShell string is written '' (e.g. C:\Users\O'Neil).
        static string Quote(string path) => path.Replace("'", "''");
        // 2026-12-20: the helper used to run with SilentlyContinue and no trace, so a failed copy (a file still locked by
        // the exiting app/AV, a stuck process) left the OLD version relaunching with no error anywhere — "update didn't
        // work" and nothing to read. Now: wait for the app, force-stop it if it is still alive after 30 s, retry the copy
        // up to 6 times, log every step to update.log and leave update-failed.txt, which the next start reports to the relay.
        Directory.CreateDirectory(UpdateLogDirectory);
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $logFile = '{{Quote(UpdateLogPath)}}'
            $failFile = '{{Quote(UpdateFailedPath)}}'
            function Write-UpdateLog($text) { try { Add-Content -Path $logFile -Value ((Get-Date -Format 's') + ' ' + $text) } catch {} }
            Remove-Item -Path $failFile -Force -ErrorAction SilentlyContinue
            Write-UpdateLog 'helper started, waiting for pid {{pid}}'
            try { Wait-Process -Id {{pid}} -Timeout 30 } catch {}
            if (Get-Process -Id {{pid}} -ErrorAction SilentlyContinue) {
                Write-UpdateLog 'app still running after 30 s, stopping it'
                Stop-Process -Id {{pid}} -Force -ErrorAction SilentlyContinue
            }
            Start-Sleep -Seconds 1
            $copied = $false
            $lastError = ''
            for ($attempt = 1; $attempt -le 6 -and -not $copied; $attempt++) {
                try {
                    Copy-Item -Path '{{Quote(stagingDir)}}\*' -Destination '{{Quote(installDir)}}' -Recurse -Force -ErrorAction Stop
                    $copied = $true
                    Write-UpdateLog ('files copied, attempt ' + $attempt)
                } catch {
                    $lastError = $_.Exception.Message
                    Write-UpdateLog ('copy attempt ' + $attempt + ' failed: ' + $lastError)
                    Start-Sleep -Seconds 3
                }
            }
            if (-not $copied) { Set-Content -Path $failFile -Value $lastError -Encoding UTF8 }
            Remove-Item -Path '{{Quote(stagingDir)}}' -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item -Path '{{Quote(localFilePath)}}' -Force -ErrorAction SilentlyContinue
            Write-UpdateLog 'starting the app'
            Start-Process -FilePath '{{Quote(exePath)}}' -WorkingDirectory '{{Quote(installDir)}}'
            Remove-Item -Path '{{Quote(scriptPath)}}' -Force -ErrorAction SilentlyContinue
            """;
        // UTF-8 WITH BOM: Windows PowerShell 5.1 reads a BOM-less script as ANSI, which turned an install
        // dir like "K:\Meduňa\Appka" into mojibake so nothing was copied and the app never relaunched.
        File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });

        // Never returns, same contract ActiveProfile.Restart already has — the update can't actually
        // land until this process (and its lock on every file in installDir) is gone.
        Environment.Exit(0);
    }
}
