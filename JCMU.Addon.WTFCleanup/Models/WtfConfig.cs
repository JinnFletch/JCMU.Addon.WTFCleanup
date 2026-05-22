namespace JinnDev.JCMU.Addon.WTFCleanup.Models;

public record WtfProfile(
    string Name,
    List<string> DeleteList,
    List<string> StopList,
    List<string> TraversalBlacklist,
    string GitTrunkName,
    string GitProjectIdentifier);