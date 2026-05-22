using System.Diagnostics;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class LockResolutionOrchestrator(
    IHostServices services,
    ProcessManager processManager,
    DeletionEngine deletionEngine)
{
    public async Task ResolveLocksAsync(CancellationToken token)
    {
        if (deletionEngine.LockedFiles.Count == 0 || token.IsCancellationRequested) return;

        services.UI.WriteLine($"\nEncountered {deletionEngine.LockedFiles.Count} File Locks. Attempting resolution...", ConsoleColor.Yellow);

        await AttemptKillsAsync(token).ConfigureAwait(false);

        if (deletionEngine.LockedFiles.Count > 0)
        {
            await WaitForFilesToClearAsync(token).ConfigureAwait(false);
        }
    }

    private async Task AttemptKillsAsync(CancellationToken token)
    {
        try
        {
            foreach (var file in deletionEngine.LockedFiles.ToList())
            {
                processManager.MapFileLocks(file);
            }

            // 1. Auto-Kill authorized processes
            await ExecuteKillsAsync(processManager.LockedProcessMap).ConfigureAwait(false);

            // 2. Nuclear Prompt for unauthorized processes
            if (processManager.UnauthorizedProcessMap.Count > 0 && !token.IsCancellationRequested)
            {
                await PromptForNuclearDestructionAsync(token).ConfigureAwait(false);
            }
        }
        finally
        {
            processManager.DisposeHandles();
        }
    }

    private async Task PromptForNuclearDestructionAsync(CancellationToken token)
    {
        services.UI.WriteLine("\n[WARNING] Files are held by UNAUTHORIZED processes.", ConsoleColor.Red);

        bool nukeAll = false;
        var processesToNuke = new Dictionary<Process, List<string>>();

        foreach (var kvp in processManager.UnauthorizedProcessMap)
        {
            if (token.IsCancellationRequested) break;

            var process = kvp.Key;
            string pName = Maybe.Try<string>(() => process.ProcessName).Match(x => x, x => "Unknown");

            if (nukeAll)
            {
                processesToNuke.Add(process, kvp.Value);
                continue;
            }

            var response = await services.PromptUserAsync($"[{pName}] is preventing deletion. Destroy it? (y/n/all)").ConfigureAwait(false);

            await response.TapAsync(ans =>
            {
                string choice = ans.Trim().ToLower();
                if (choice == "all")
                {
                    nukeAll = true;
                    processesToNuke.Add(process, kvp.Value);
                }
                else if (choice == "y" || choice == "yes")
                {
                    processesToNuke.Add(process, kvp.Value);
                }
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        }

        if (processesToNuke.Count > 0)
        {
            await ExecuteKillsAsync(processesToNuke).ConfigureAwait(false);
        }
    }

    private async Task ExecuteKillsAsync(Dictionary<Process, List<string>> processMap)
    {
        foreach (var process in processMap.Keys.ToList())
        {
            var killResult = await processManager.TryKillProcessAsync(process).ConfigureAwait(false);

            // MapAsync only executes if killResult succeeded. 
            // We use it as a pipeline step to trigger the deletions without breaking Monad chain.
            killResult.Bind(_ =>
            {
                foreach (var file in processMap[process])
                {
                    Maybe.Try(() => File.Delete(file))
                        .Tap(x =>
                        {
                            deletionEngine.LockedFiles.Remove(file);
                            services.UI.WriteLine($"\nLock Released & Deleted: {deletionEngine.FormatPath(file)}", ConsoleColor.Green);
                        });
                }
                return Maybe.Some(true);
            });
        }
    }

    private async Task WaitForFilesToClearAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested || deletionEngine.LockedFiles.Count == 0) return;

        services.UI.WriteLine("\n[ACTION REQUIRED] Manually close any remaining applications to continue, or press CTRL+C to abort.", ConsoleColor.White);

        while (deletionEngine.LockedFiles.Count > 0 && !token.IsCancellationRequested)
        {
            for (int i = deletionEngine.LockedFiles.Count - 1; i >= 0; i--)
            {
                string file = deletionEngine.LockedFiles[i];
                Maybe.Try(() => File.Delete(file))
                    .Tap(x =>
                    {
                        deletionEngine.LockedFiles.Remove(file);
                        services.UI.WriteLine($"\nLock Released & Deleted: {deletionEngine.FormatPath(file)}", ConsoleColor.Green);
                    });
            }

            if (deletionEngine.LockedFiles.Count > 0 && !token.IsCancellationRequested)
            {
                services.UI.Write(".", ConsoleColor.DarkGray);
                await Maybe.TryAsync(() => Task.Delay(2000, token)).ConfigureAwait(false);
            }
        }

        if (token.IsCancellationRequested)
        {
            services.UI.WriteLine("\n\nCleanup aborted by user.", ConsoleColor.Yellow);
        }
    }
}