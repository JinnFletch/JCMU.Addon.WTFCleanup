using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.JCMU.SDK.Models;
using JinnDev.Utilities.Monad;
using JinnDev.Utilities.CommandLine;
using JinnDev.JCMU.Addon.WTFCleanup.Services;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup;

public class WtfCleanupAddon : IJcmuAddon
{
    public async Task<Maybe<int>> ExecuteAsync(ActionContext context)
    {
        if (string.IsNullOrWhiteSpace(context.TargetDirectory) || !Directory.Exists(context.TargetDirectory))
        {
            return Maybe.None<int>("Target directory is invalid or does not exist.");
        }

        context.HostServices.Logger.LogInfo($"Initiating WTFCleanup Menu on: {context.TargetDirectory}");

        var storage = new ProfileStorageService(context.HostServices.Settings);
        var wizard = new ProfileWizardHelper(context.HostServices);
        var orchestrator = new ProfileOrchestrator(context.HostServices, storage, wizard);

        // 1. Load Profiles & Run the Interactive Menu
        return await storage.LoadProfilesAsync()
            .OrElseAsync(x => Task.FromResult(Maybe.None<List<WtfProfile>>("Failed to load profiles. Check local AppData permissions.")))
            .BindAsync(profiles => orchestrator.RunMenuAsync(profiles, context.Token))
            .BindAsync(async (WtfProfile profile) =>
            {
                // 2. Profile Selected! Boot up the Cleanup Engine.
                context.HostServices.UI.WriteLine($"\nExecuting Profile: [{profile.Name}]", ConsoleColor.Green);

                var runner = new StatelessRunner();
                var gitDiagnostics = new GitDiagnostics(runner, profile);
                var deletionEngine = new DeletionEngine(context.HostServices.UI, context.HostServices.Logger, context.TargetDirectory);
                var processManager = new ProcessManager(context.HostServices.UI, profile);
                var lockOrchestrator = new LockResolutionOrchestrator(context.HostServices.UI, processManager, deletionEngine);
                var traversalEngine = new TraversalEngine(profile, gitDiagnostics, deletionEngine);

                bool requiresReTraversal;
                do
                {
                    requiresReTraversal = false;
                    deletionEngine.LockedFiles.Clear();

                    await traversalEngine.ManageFolderAsync(context.TargetDirectory, context.Token).ConfigureAwait(false);

                    if (deletionEngine.LockedFiles.Count > 0 && !context.Token.IsCancellationRequested)
                    {
                        await lockOrchestrator.ResolveLocksAsync(context.Token).ConfigureAwait(false);

                        // Clean up orphaned parent directories if locks were resolved.
                        if (deletionEngine.LockedFiles.Count == 0 && !context.Token.IsCancellationRequested)
                        {
                            requiresReTraversal = true;
                        }
                    }
                }
                while (requiresReTraversal && !context.Token.IsCancellationRequested);

                // 3. Finalization
                FlushGitMaintenanceWarnings(context.HostServices.UI, gitDiagnostics);

                context.HostServices.Logger.LogInfo($"WTFCleanup execution concluded for profile [{profile.Name}].");

                return Maybe.Some(context.Token.IsCancellationRequested ? -1 : 5);
            }).ConfigureAwait(false);
    }

    private static void FlushGitMaintenanceWarnings(IHostUI ui, GitDiagnostics diagnostics)
    {
        if (diagnostics.MaintenanceMessages.Count == 0) return;

        ui.WriteLine("\n[Git Maintenance Warnings]", ConsoleColor.Red);
        foreach (var msg in diagnostics.MaintenanceMessages)
        {
            ui.WriteLine($"  - {msg}", ConsoleColor.Red);
        }
    }
}