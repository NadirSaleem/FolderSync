namespace FolderSync.Engine;

/// <summary>
/// Shared file locations for the CLI and GUI, so a pair added in one tool shows up in the other.
/// </summary>
/// <remarks>
/// Every path the app keeps under the user's profile is derived here and nowhere else.
/// <see cref="StateStore"/> used to work out its own directory from the same two pieces, which
/// meant the location was written down twice: pointing the app at a different profile moved
/// pairs.json and settings.json but left the snapshots behind in the real one, so the two halves
/// of the app's data could end up in different places.
/// </remarks>
public static class AppPaths
{
    private static readonly string ConfigDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FolderSync");

    public static string PairsFilePath => Path.Combine(ConfigDirectory, "pairs.json");

    /// <summary>GUI-only preferences (currently just the colour theme). The CLI never reads this.</summary>
    public static string SettingsFilePath => Path.Combine(ConfigDirectory, "settings.json");

    /// <summary>
    /// Where <see cref="StateStore"/> keeps per-pair snapshots and run summaries. A directory
    /// rather than a file path: the names inside it are made from pair names, which is the
    /// store's business, not this class's.
    /// </summary>
    /// <remarks>
    /// Not created here. Reading pairs.json is no reason to leave an empty State folder behind,
    /// so whoever writes into it creates it.
    /// </remarks>
    public static string StateDirectoryPath => Path.Combine(ConfigDirectory, "State");

    static AppPaths()
    {
        Directory.CreateDirectory(ConfigDirectory);
    }
}
