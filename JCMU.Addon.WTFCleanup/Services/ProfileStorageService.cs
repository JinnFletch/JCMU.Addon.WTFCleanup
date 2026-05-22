using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;
using JinnDev.JCMU.Addon.WTFCleanup.Models;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class ProfileStorageService(IAddonSettings settings)
{
    private const string ProfilesKey = "WTFCleanup.Profiles";

    public static WtfProfile GetDefaultProfile() => new WtfProfile(
            Name: "Default",
            DeleteList: ["bin", "obj", ".vs", "packages", "TestResults", "dist", "node_modules", "bower_components"],
            StopList: ["msbuild", "dotnet", "vbc", "csc", "node", "devenv", "ServiceHub.TestWindowStoreHost", "ServiceHub.RoslynCodeAnalysisService", "ServiceHub.Host.CLR.x64"],
            TraversalBlacklist: [".git", ".svn", ".idea"]
        );

    /// <summary>
    /// Loads the profiles from the host. Guarantees the list is never empty and 'Default' is always index 0.
    /// </summary>
    public async Task<Maybe<List<WtfProfile>>> LoadProfilesAsync()
    {
        return await settings.GetValueAsync<List<WtfProfile>>(ProfilesKey)
            .BindAsync(profiles =>
            {
                // Consider a "successful return" of no profiles as a failure.
                if (profiles == null || profiles.Count == 0)
                    return Maybe.None<List<WtfProfile>>(); 
                return profiles;
            })
            .OrElseAsync(async profileResult =>
            {
                // If failed from host OR from "considered" failure above, set the defaults:
                var defaults = new List<WtfProfile> { GetDefaultProfile() };
                await SaveProfilesAsync(defaults).ConfigureAwait(false);
                return defaults;
            })
            .BindAsync(async profiles =>
            {
                // Enforce that "Default" must be the first item and cannot be permanently deleted.
                if (profiles.FindIndex(x => x.Name == "Default") != 0)
                {
                    profiles.RemoveAll(x => x.Name == "Default");
                    profiles.Insert(0, GetDefaultProfile());

                    // returning here ensures the chained result of the Save call is passed on
                    return await SaveProfilesAsync(profiles)
                        .BindAsync(x => Task.FromResult(Maybe.Some(profiles)))
                        .ConfigureAwait(false);
                }

                return profiles;
            })
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Safely saves the profile list back to the JCMU persistent settings.
    /// </summary>
    public Task<Maybe> SaveProfilesAsync(List<WtfProfile> profiles)
        => settings.SetValueAsync(ProfilesKey, profiles);
}