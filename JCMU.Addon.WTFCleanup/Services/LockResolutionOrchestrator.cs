using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class LockResolutionOrchestrator(
    IHostUI ui,
    ProcessManager processManager,
    DeletionEngine deletionEngine)
{
    /// <summary>
    /// Processes all trapped Error 32 locks. Attempts automated kills first, then falls back to interactive polling.
    /// </summary>
    public async Task ResolveLocksAsync(CancellationToken token)
    {
        if (deletionEngine.LockedFiles.Count == 0 || token.IsCancellationRequested) return;

        ui.WriteLine($"\nEncountered {deletionEngine.LockedFiles.Count} File Locks. Attempting resolution...", ConsoleColor.Yellow);

        await AttemptAutomatedKillsAsync().ConfigureAwait(false);

        if (deletionEngine.LockedFiles.Count > 0)
        {
            await WaitForFilesToClearAsync(token).ConfigureAwait(false);
        }
    }

    private async Task AttemptAutomatedKillsAsync()
    {
        try
        {
            // Map PIDs and validate against the whitelist
            foreach (var file in deletionEngine.LockedFiles.ToList()) // ToList to avoid concurrent modification
            {
                processManager.TryMapAndValidateLock(file);
            }

            // Execute resilient kills on authorized processes
            foreach (var process in processManager.LockedProcessMap.Keys.ToList())
            {
                var killResult = await processManager.TryKillProcessAsync(process).ConfigureAwait(false);
                if (killResult.HasValue)
                {
                    // Process died. Immediately try to delete the files it was holding.
                    var associatedFiles = processManager.LockedProcessMap[process];
                    foreach (var file in associatedFiles)
                    {
                        TryDeleteFile(file);
                    }
                }
            }
        }
        finally
        {
            processManager.DisposeHandles();
        }
    }

    private async Task WaitForFilesToClearAsync(CancellationToken token)
    {
        ui.WriteLine("\n[ACTION REQUIRED] The following files are locked by unauthorized processes.", ConsoleColor.White);
        foreach (var file in deletionEngine.LockedFiles)
        {
            ui.WriteLine($"  -> {deletionEngine.FormatPath(file)}", ConsoleColor.Yellow);
        }

        ui.WriteLine("\nManually close the locking applications to continue, or press CTRL+C to abort cleanup.", ConsoleColor.White);

        while (deletionEngine.LockedFiles.Count > 0 && !token.IsCancellationRequested)
        {
            // Iterate backwards to safely remove items during traversal without shifting indexes.
            for (int i = deletionEngine.LockedFiles.Count - 1; i >= 0; i--)
            {
                TryDeleteFile(deletionEngine.LockedFiles[i]);
            }

            if (deletionEngine.LockedFiles.Count > 0 && !token.IsCancellationRequested)
            {
                ui.Write(".", ConsoleColor.DarkGray);
                // TryAsync gracefully swallows the TaskCanceledException if CTRL+C is pressed during the delay.
                await Maybe.TryAsync(() => Task.Delay(2000, token)).ConfigureAwait(false);
            }
        }

        if (token.IsCancellationRequested)
        {
            ui.WriteLine("\n\nCleanup aborted by user.", ConsoleColor.Yellow);
        }
    }

    private void TryDeleteFile(string filePath)
    {
        Maybe.Try(() => File.Delete(filePath))
            .Tap(_ =>
            {
                deletionEngine.LockedFiles.Remove(filePath);
                ui.WriteLine($"\nLock Released & Deleted: {deletionEngine.FormatPath(filePath)}", ConsoleColor.Green);
            });
    }
}