using System.Diagnostics;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class ProcessManager(IHostUI ui, WtfProfile config)
{
    private readonly HashSet<int> _blacklistedPids = [];

    public Dictionary<Process, List<string>> LockedProcessMap { get; } = [];
    public Dictionary<Process, List<string>> UnauthorizedProcessMap { get; } = [];

    public void MapFileLocks(string filePath)
    {
        RestartManagerInterop.GetLockingProcessIds(filePath)
            .Tap(pids =>
            {
                foreach (var pid in pids)
                {
                    if (_blacklistedPids.Contains(pid)) continue;

                    Maybe.Try<Process>(() => Process.GetProcessById(pid))
                        .Tap(p => EvaluateAndStoreProcess(p, filePath));
                }
            });
    }

    private void EvaluateAndStoreProcess(Process p, string filePath)
    {
        string pName = Maybe.Try<string>(() => p.ProcessName).Match(x => x, _ => string.Empty);
        bool isAuthorized = config.StopList.Any(s => s.Equals(pName, StringComparison.OrdinalIgnoreCase));

        var targetMap = isAuthorized ? LockedProcessMap : UnauthorizedProcessMap;

        var existing = targetMap.Keys.FirstOrDefault(k => k.Id == p.Id);
        if (existing != null)
        {
            targetMap[existing].Add(filePath);
            p.Dispose();
        }
        else
        {
            targetMap.Add(p, [filePath]);
        }
    }

    /// <summary>
    /// Attempts to forcefully terminate the process and polls for its death.
    /// Returns SUCCESS if dead, NONE if it failed or timed out.
    /// </summary>
    public async Task<Maybe> TryKillProcessAsync(Process process)
    {
        int pid = process.Id;
        // Process::ProcessName is not a simple field, it has logic that can throw.
        string pName = Maybe.Try<string>(() => process.ProcessName).Match(x => x, x => "Unknown");

        return await Maybe.Try<bool>(() =>
        {
            process.Kill(true);
            return true;
        })
        .TapNone(_ =>
        {
            _blacklistedPids.Add(pid);
            ui.WriteLine($"\nFailed to kill [{pName}] (PID: {pid}).", ConsoleColor.Red);
        })
        .BindAsync(async _ =>
        {
            await Task.Delay(2000).ConfigureAwait(false); // Give OS time to tear down tree

            for (int i = 0; i < 120; i++) // Max 60 seconds (120 * 500ms)
            {
                // If Process::HasExited throws Access Denied, it's usually dead/tearing down. Fallback to true.
                bool isDead = Maybe.Try<bool>(() => process.HasExited).Match(x => x, x => true);

                if (isDead)
                {
                    ui.Write(".", ConsoleColor.Green);
                    return Maybe.SUCCESS;
                }

                ui.Write(".", ConsoleColor.Yellow);
                await Task.Delay(500).ConfigureAwait(false);
            }

            _blacklistedPids.Add(pid);
            return Maybe.Fail($"Timeout waiting for {pName} to die.");
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Safely disposes all unmanaged Process handles stored in the dictionary.
    /// </summary>
    public void DisposeHandles()
    {
        foreach (var process in LockedProcessMap.Keys.Concat(UnauthorizedProcessMap.Keys))
        {
            Maybe.Try(() => process.Dispose()); // Catch and swallow disposal errors natively
        }
        LockedProcessMap.Clear();
        UnauthorizedProcessMap.Clear();
    }
}