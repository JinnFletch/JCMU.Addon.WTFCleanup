using System.Text.RegularExpressions;
using JinnDev.Utilities.CommandLine;
using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class GitDiagnostics(IStatelessRunner runner, WtfProfile config)
{
    // Caches warnings discovered during traversal for display at the end.
    public List<string> MaintenanceMessages { get; } = [];

    // Tracks evaluated paths to prevent running diagnostics on sub-folders of a repo.
    private readonly HashSet<string> _bypassedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Executes the diagnostic suite if a project identifier is found and it hasn't been bypassed.
    /// </summary>
    public async Task RunDiagnosticsAsync(string folderPath, CancellationToken token)
    {
        if (_bypassedPaths.Any(folderPath.StartsWith)) return;

        var identifiers = config.GitProjectIdentifier.Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries);

        bool hasProjectFile = identifiers.Any(id =>
            Directory.EnumerateFiles(folderPath, id.Trim(), SearchOption.TopDirectoryOnly).Any());
        if (!hasProjectFile) return;

        bool hasGitFolder = Directory.Exists(Path.Combine(folderPath, ".git"));
        if (!hasGitFolder)
        {
            MaintenanceMessages.Add($"[{Path.GetFileName(folderPath)}] has a project file but no .git repository.");
            return;
        }

        // Project has a .git repo. Blacklist it so we don't run diagnostics on its children.
        _bypassedPaths.Add(folderPath);

        await CheckBranchTrackingAsync(folderPath, token).ConfigureAwait(false);
        await CheckDirtyStateAsync(folderPath, token).ConfigureAwait(false);
    }

    private async Task CheckBranchTrackingAsync(string folderPath, CancellationToken token)
    {
        var request = CommandBuilder.Create("git")
            .WithArgument("branch")
            .WithArgument("-vv")
            .InDirectory(folderPath)
            .WithCancellation(token)
            .Build();

        await runner.RunBufferedAsync(request)
            .EnsureSuccessAsync()
            .TapAsync(result =>
            {
                var lines = result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var activeBranch = lines.FirstOrDefault(l => l.StartsWith("* "));

                if (string.IsNullOrWhiteSpace(activeBranch))
                {
                    MaintenanceMessages.Add($"[{Path.GetFileName(folderPath)}] does not track any branches.");
                    return;
                }

                // Regex matches: * branch-name 123abc4 [origin/branch-name: ahead 1] Commit message
                var match = Regex.Match(activeBranch, @"^\*\s+([^\s]+)\s+[\d\w]{7,40}\s+\[origin/([^\]:]+)(?::.*)?\]");

                if (!match.Success)
                {
                    MaintenanceMessages.Add($"[{Path.GetFileName(folderPath)}] does not track any origin branches.");
                }
                else
                {
                    string trackedOrigin = match.Groups[2].Value;
                    if (!trackedOrigin.Equals(config.GitTrunkName, StringComparison.OrdinalIgnoreCase))
                    {
                        MaintenanceMessages.Add($"[{Path.GetFileName(folderPath)}] does not track the '{config.GitTrunkName}' trunk.");
                    }
                }
            })
            .ConfigureAwait(false);
    }

    private async Task CheckDirtyStateAsync(string folderPath, CancellationToken token)
    {
        var request = CommandBuilder.Create("git")
            .WithArgument("status")
            .WithArgument("--porcelain")
            .InDirectory(folderPath)
            .WithCancellation(token)
            .Build();

        await runner.RunBufferedAsync(request)
            .EnsureSuccessAsync()
            .TapAsync(result =>
            {
                if (!string.IsNullOrWhiteSpace(result.StandardOutput))
                {
                    MaintenanceMessages.Add($"[{Path.GetFileName(folderPath)}] has uncommitted changes.");
                }
            })
            .ConfigureAwait(false);
    }
}