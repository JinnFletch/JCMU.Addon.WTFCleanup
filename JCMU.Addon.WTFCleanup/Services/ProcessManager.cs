using System.Diagnostics;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class ProcessManager(IHostUI ui, WtfProfile config)
{
    private readonly HashSet<int> _blacklistedPids = [];

    // Maps a live Process handle to the list of file paths it is locking
    public Dictionary<Process, List<string>> LockedProcessMap { get; } = [];

    /// <summary>
    /// Identifies processes locking the file and maps them. 
    /// Returns Some(true) if fully authorized and mapped, Some(false) if unauthorized/blacklisted.
    /// </summary>
    public Maybe<bool> TryMapAndValidateLock(string filePath)
    {
        return RestartManagerInterop.GetLockingProcessIds(filePath)
            .Bind(pids =>
            {
                if (pids.Count == 0) return Maybe.Some(false);

                var currentProcesses = new List<Process>();

                foreach (var pid in pids)
                {
                    if (_blacklistedPids.Contains(pid)) return Maybe.Some(false);

                    // Try to bind live process; if it throws (died naturally), it skips the Tap.
                    Maybe.Try<Process>(() => Process.GetProcessById(pid))
                        .Tap(p => currentProcesses.Add(p));
                }

                if (currentProcesses.Count == 0) return Maybe.Some(true); // All died organically

                bool isAuthorized = currentProcesses.All(p =>
                {
                    string pName = Maybe.Try<string>(() => p.ProcessName).Match(x => x, _ => string.Empty);
                    return config.StopList.Any(s => s.Equals(pName, StringComparison.OrdinalIgnoreCase));
                });

                if (!isAuthorized)
                {
                    currentProcesses.ForEach(p => p.Dispose());
                    return Maybe.Some(false);
                }

                // Authorized: Map them, disposing duplicates to prevent handle leaks.
                foreach (var p in currentProcesses)
                {
                    var existing = LockedProcessMap.Keys.FirstOrDefault(k => k.Id == p.Id);
                    if (existing != null)
                    {
                        LockedProcessMap[existing].Add(filePath);
                        p.Dispose();
                    }
                    else
                    {
                        LockedProcessMap.Add(p, [filePath]);
                    }
                }

                return Maybe.Some(true);
            })
            .OrElse(_ => false); // If GetLockingProcessIds failed completely, fallback to false.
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
        foreach (var process in LockedProcessMap.Keys)
        {
            Maybe.Try(() => process.Dispose()); // Catch and swallow disposal errors natively
        }
        LockedProcessMap.Clear();
    }
}