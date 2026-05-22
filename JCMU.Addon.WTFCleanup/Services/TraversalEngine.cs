using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class TraversalEngine(
    WtfProfile config,
    GitDiagnostics gitDiagnostics,
    DeletionEngine deletionEngine)
{
    /// <summary>
    /// Recursively traverses the directory tree, executing diagnostics and triggering deletions.
    /// </summary>
    /// <param name="currentPath">The current directory being evaluated.</param>
    /// <param name="token">Cancellation token to abort deep traversals safely.</param>
    public async Task ManageFolderAsync(string currentPath, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        // Note: The diagnostic engine maintains its own HashSet to prevent running on child folders.
        await gitDiagnostics.RunDiagnosticsAsync(currentPath, token).ConfigureAwait(false);

        // Get subdirectories gracefully, bypassing the node entirely if access is denied.
        var subDirs = Maybe.Try<string[]>(() => Directory.GetDirectories(currentPath)).Match(x => x, _ => []);

        foreach (var subDir in subDirs)
        {
            if (token.IsCancellationRequested) break;

            string folderName = Path.GetFileName(subDir);

            // 1. Blacklist Check: Do not delete, do not recurse.
            if (config.TraversalBlacklist.Any(b => b.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // 2. Symlink/Junction Check: Safe delete, do not recurse.
            if (deletionEngine.SafelyHandleSymlink(subDir))
            {
                continue;
            }

            // 3. Deletion Target Check
            if (config.DeleteList.Any(d => d.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
            {
                // Execute bulk deletion. (If locks exist, DeletionEngine falls back to granular file trapping).
                deletionEngine.AttemptBulkDelete(subDir);
                // Do not recurse into a folder we just asked the OS to delete.
                continue;
            }

            // 4. No Match: Recurse deeper into the tree.
            await ManageFolderAsync(subDir, token).ConfigureAwait(false);
        }
    }
}