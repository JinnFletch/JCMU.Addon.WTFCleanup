using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class DeletionEngine(IHostUI ui, IPluginLogger logger, string basePath)
{
    // Caches files that threw Error 32 (In Use) during granular deletion.
    public List<string> LockedFiles { get; } = [];

    /// <summary>
    /// Evaluates if the path is a junction/symlink and safely deletes the link without touching contents.
    /// Returns true if it was a symlink, false if it is a standard directory.
    /// </summary>
    public bool SafelyHandleSymlink(string directoryPath)
    {
        return Maybe.Try<bool>(() =>
        {
            var attributes = File.GetAttributes(directoryPath);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // Delete the link itself, never recursive.
                Directory.Delete(directoryPath, false);
                ui.WriteLine($"Unlinked Junction: {FormatPath(directoryPath)}", ConsoleColor.Green);
                return true;
            }
            return false;
        }).Match(x => x, _ => false); // If GetAttributes throws, assume it's not a symlink and proceed.
    }

    /// <summary>
    /// Attempts a fast, native bulk deletion. If it encounters a file lock, it falls back to granular deletion.
    /// </summary>
    public void AttemptBulkDelete(string directoryPath)
    {
        Maybe.Try(() => Directory.Delete(directoryPath, true))
            .Tap(_ => ui.WriteLine($"Deleted: {FormatPath(directoryPath)}", ConsoleColor.Green))
            .TapNone(err =>
            {
                if (err.Exception is IOException ioEx && (ioEx.HResult & 0x0000FFFF) == 32)
                {
                    // File is in use. Fallback to granular walking to trap the specific file.
                    GranularDeleteFiles(directoryPath);
                }
                else if (err.Exception is UnauthorizedAccessException)
                {
                    // Complete privilege boundary failure. Do not push to LockedFiles, just skip it.
                    logger.LogError($"Permission Denied. Bypassing: {directoryPath}");
                }
            });
    }

    /// <summary>
    /// Walks a directory tree manually, deleting files one by one to trap the specific Error 32 locks.
    /// </summary>
    private void GranularDeleteFiles(string directoryPath)
    {
        Maybe.Try(() =>
        {
            foreach (var file in Directory.EnumerateFiles(directoryPath))
            {
                Maybe.Try(() => File.Delete(file))
                    .TapNone(err =>
                    {
                        if (err.Exception is IOException ioEx && (ioEx.HResult & 0x0000FFFF) == 32)
                        {
                            LockedFiles.Add(file);
                        }
                    });
            }

            foreach (var subDir in Directory.EnumerateDirectories(directoryPath))
            {
                if (SafelyHandleSymlink(subDir)) continue;

                GranularDeleteFiles(subDir);

                // Attempt to clean up the now-empty subfolder. 
                // If it fails (because a LockedFile remains inside it), swallow it. The lock loop will handle it later.
                Maybe.Try(() => Directory.Delete(subDir, false));
            }

            // Attempt to clean up the root folder.
            Maybe.Try(() => Directory.Delete(directoryPath, false));
        })
        .TapNone(err =>
        {
            if (err.Exception is UnauthorizedAccessException)
                logger.LogError($"Permission Denied during granular walk: {directoryPath}");
        });
    }

    /// <summary>
    /// Replaces the absolute root directory path with '%basePath%' to reduce visual noise in the UI.
    /// </summary>
    public string FormatPath(string absolutePath)
    {
        return absolutePath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)
            ? $"%basePath%{absolutePath[basePath.Length..]}"
            : absolutePath;
    }
}