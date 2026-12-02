namespace FolderSync.Engine;

/// <summary>
/// Shared file locations for the CLI and GUI, so a pair added in one tool shows up in the other.
/// </summary>
public static class AppPaths
{
    private static readonly string ConfigDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FolderSync");

    public static string PairsFilePath => Path.Combine(ConfigDirectory, "pairs.json");

    /// <summary>GUI-only preferences (currently just the colour theme). The CLI never reads this.</summary>
    public static string SettingsFilePath => Path.Combine(ConfigDirectory, "settings.json");

    static AppPaths()
    {
        Directory.CreateDirectory(ConfigDirectory);
    }
}
