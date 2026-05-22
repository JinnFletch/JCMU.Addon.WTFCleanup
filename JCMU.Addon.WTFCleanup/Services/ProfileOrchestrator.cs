using System.Text.Json;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class ProfileOrchestrator(IHostServices services, ProfileStorageService storage, ProfileWizardHelper wizard)
{
    public async Task<Maybe<WtfProfile>> RunMenuAsync(List<WtfProfile> profiles, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            PrintMainMenu(profiles);

            var selection = await services.PromptUserAsync("> ")
                .BindAsync(cmd => ProcessCommandAsync(cmd.Trim(), profiles))
                .ConfigureAwait(false);

            // Match handles the branch logic natively without accessing .Value or .HasValue
            var (isResolved, profileToReturn) = selection.Match(
                some: p => (true, Maybe.Some(p)),
                none: err =>
                {
                    // "CONTINUE" is our silent signal that a sub-menu (Add/Edit/Delete) completed successfully
                    if (err.Message == "CONTINUE") return (false, Maybe.None<WtfProfile>());

                    // Bubble up real cancellations to break the loop
                    if (err.Message == "Prompt cancelled.") return (true, Maybe.None<WtfProfile>(err.Message));

                    // Validation errors are printed, and we loop again
                    services.UI.WriteLine(err.Message, ConsoleColor.Red);
                    return (false, Maybe.None<WtfProfile>());
                });

            if (isResolved) return profileToReturn;
        }

        return Maybe.None<WtfProfile>("Cancelled by user.");
    }

    private Task<Maybe<WtfProfile>> ProcessCommandAsync(string cmd, List<WtfProfile> profiles)
    {
        return cmd switch
        {
            var c when c.Equals("Add", StringComparison.OrdinalIgnoreCase)
                => AddProfileAsync(profiles).BindAsync(x => Task.FromResult(Maybe.None<WtfProfile>("CONTINUE"))),

            var c when c.StartsWith("Delete ", StringComparison.OrdinalIgnoreCase)
                => DeleteProfileAsync(profiles, c).BindAsync(x => Task.FromResult(Maybe.None<WtfProfile>("CONTINUE"))),

            var c when c.StartsWith("Edit ", StringComparison.OrdinalIgnoreCase)
                => EditProfileAsync(profiles, c).BindAsync(x => Task.FromResult(Maybe.None<WtfProfile>("CONTINUE"))),

            var c when int.TryParse(c, out int idx) && idx > 0 && idx <= profiles.Count
                => Task.FromResult(Maybe.Some(profiles[idx - 1])),

            _ => Task.FromResult(Maybe.None<WtfProfile>("Invalid input. Please try again."))
        };
    }

    private void PrintMainMenu(List<WtfProfile> profiles)
    {
        services.UI.WriteLine("\n--- WTFCleanup Profile Manager ---", ConsoleColor.Cyan);
        services.UI.WriteLine("Type \"Add\" to add a new profile with our wizard", ConsoleColor.White);
        services.UI.WriteLine("Type \"Delete #\" to delete a profile", ConsoleColor.White);
        services.UI.WriteLine("Type \"Edit #\" to view or edit a profile", ConsoleColor.White);
        services.UI.WriteLine("\nProfiles:", ConsoleColor.Cyan);

        for (int i = 0; i < profiles.Count; i++)
        {
            services.UI.WriteLine($"{i + 1}. {profiles[i].Name}", ConsoleColor.Yellow);
        }
    }

    private async Task<Maybe> AddProfileAsync(List<WtfProfile> profiles)
    {
        var defaultCfg = ProfileStorageService.GetDefaultProfile();

        var newProfileResult = await (
            from name in wizard.PromptForStringAsync("Name", "A descriptive name for your profile.")
            from del in wizard.PromptForListAsync("DeleteList", "Folders to be targeted.", defaultCfg.DeleteList)
            from stop in wizard.PromptForListAsync("StopList", "Processes permitted to be killed.", defaultCfg.StopList)
            from blk in wizard.PromptForListAsync("TraversalBlacklist", "Folders to completely ignore.", defaultCfg.TraversalBlacklist)
            from trnk in wizard.PromptForStringAsync("GitTrunkName", "The expected default branch.", defaultCfg.GitTrunkName)
            from proj in wizard.PromptForStringAsync("GitProjectIdentifier", "File identifier for a project root.", defaultCfg.GitProjectIdentifier)
            select new WtfProfile(name, del, stop, blk, trnk, proj)
        ).ConfigureAwait(false);

        return await newProfileResult.BindAsync(async p =>
        {
            profiles.Add(p);
            return await storage.SaveProfilesAsync(profiles)
                .TapAsync(async x => services.UI.WriteLine($"\nProfile '{p.Name}' created successfully!", ConsoleColor.Green))
                .ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private Task<Maybe> DeleteProfileAsync(List<WtfProfile> profiles, string cmd)
    {
        return Maybe.Try<int>(() =>
        {
            if (!int.TryParse(cmd[7..].Trim(), out int idx) || idx <= 0 || idx > profiles.Count)
                throw new Exception("Invalid profile number.");
            if (idx == 1)
                throw new Exception("Cannot delete the Default profile.");

            return idx;
        })
        .BindAsync(async idx =>
        {
            services.UI.WriteLine($"Deleted profile: {profiles[idx - 1].Name}", ConsoleColor.Green);
            profiles.RemoveAt(idx - 1);
            return await storage.SaveProfilesAsync(profiles).ConfigureAwait(false);
        });
    }

    private Task<Maybe> EditProfileAsync(List<WtfProfile> profiles, string cmd)
    {
        return Maybe.Try<int>(() =>
        {
            if (!int.TryParse(cmd[5..].Trim(), out int idx) || idx <= 0 || idx > profiles.Count)
                throw new Exception("Invalid profile number.");
            return idx;
        })
        .BindAsync(async idx =>
        {
            var p = profiles[idx - 1];
            PrintEditMenu(p);

            return await services.PromptUserAsync("> ")
                .BindAsync(choice => ExecuteEditChoiceAsync(choice.Trim(), p))
                .TapAsync(async newP =>
                {
                    profiles[idx - 1] = newP;
                    await storage.SaveProfilesAsync(profiles).ConfigureAwait(false);
                    services.UI.WriteLine("\nProfile updated!", ConsoleColor.Green);
                })
                .BindAsync(_ => Task.FromResult(Maybe.SUCCESS)) // Downcast back to valueless Maybe
                .ConfigureAwait(false);
        });
    }

    private void PrintEditMenu(WtfProfile p)
    {
        services.UI.WriteLine($"\nProfile: {p.Name}", ConsoleColor.Cyan);
        services.UI.WriteLine("Select a number to edit.", ConsoleColor.White);
        services.UI.WriteLine($"1. Name: {p.Name}");
        services.UI.WriteLine($"2. DeleteList: {JsonSerializer.Serialize(p.DeleteList)}");
        services.UI.WriteLine($"3. StopList: {JsonSerializer.Serialize(p.StopList)}");
        services.UI.WriteLine($"4. TraversalBlacklist: {JsonSerializer.Serialize(p.TraversalBlacklist)}");
        services.UI.WriteLine($"5. GitTrunkName: {p.GitTrunkName}");
        services.UI.WriteLine($"6. GitProjectIdentifier: {p.GitProjectIdentifier}");
    }

    private Task<Maybe<WtfProfile>> ExecuteEditChoiceAsync(string choice, WtfProfile p)
    {
        return choice switch
        {
            "1" => wizard.PromptForStringAsync("Name", "", p.Name).MapAsync(v => p with { Name = v }),
            "2" => wizard.PromptForListAsync("DeleteList", "", p.DeleteList).MapAsync(v => p with { DeleteList = v }),
            "3" => wizard.PromptForListAsync("StopList", "", p.StopList).MapAsync(v => p with { StopList = v }),
            "4" => wizard.PromptForListAsync("TraversalBlacklist", "", p.TraversalBlacklist).MapAsync(v => p with { TraversalBlacklist = v }),
            "5" => wizard.PromptForStringAsync("GitTrunkName", "", p.GitTrunkName).MapAsync(v => p with { GitTrunkName = v }),
            "6" => wizard.PromptForStringAsync("GitProjectIdentifier", "", p.GitProjectIdentifier).MapAsync(v => p with { GitProjectIdentifier = v }),
            _ => Task.FromResult(Maybe.None<WtfProfile>("Invalid selection."))
        };
    }
}