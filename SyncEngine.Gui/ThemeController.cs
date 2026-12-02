using System.Text.Json;
using System.Text.Json.Serialization;
using FolderSync.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FolderSync.Gui;

/// <summary>
/// Switches the window between the themes in <see cref="AppTheme"/> and remembers the choice.
///
/// Every themed colour in the UI comes from one of a handful of <see cref="SolidColorBrush"/>
/// instances declared once in MainView.xaml. Switching theme mutates those instances' Color
/// rather than replacing them, so everything already drawn with them repaints — no need to
/// rebuild the visual tree or restart the app.
/// </summary>
internal sealed class ThemeController
{
    private readonly ResourceDictionary _resources;

    public AppTheme Current { get; private set; } = AppTheme.Default;

    /// <param name="resources">
    /// MainView's resource dictionary, which holds the themed brushes. Accent overrides live
    /// here too: a ThemeResource lookup from a control inside MainView walks up the tree and
    /// finds ours before the app-level (system accent) one.
    /// </param>
    public ThemeController(ResourceDictionary resources)
    {
        _resources = resources;
    }

    /// <summary>Applies the theme last chosen, or Blue the first time the app runs.</summary>
    public void ApplySaved() => Apply(AppTheme.ByName(LoadSavedName()), remember: false);

    public void Apply(AppTheme theme) => Apply(theme, remember: true);

    /// <param name="remember">
    /// False on startup: the theme being applied is the one already on disk, so there's nothing
    /// to write and no reason to touch the file on every launch.
    /// </param>
    private void Apply(AppTheme theme, bool remember)
    {
        Current = theme;

        SetBrush("DetailPaneBrush", theme.Pane);
        SetBrush("SidebarBrush", theme.Sidebar);

        // WinUI's dark theme derives the accent button's hover and pressed fills by dropping
        // the accent to 90% and 80% opacity, so do the same here.
        var accent = theme.Accent ?? SystemAccent();
        SetBrush("AccentFillColorDefaultBrush", accent);
        SetBrush("AccentFillColorSecondaryBrush", WithAlpha(accent, 0.9));
        SetBrush("AccentFillColorTertiaryBrush", WithAlpha(accent, 0.8));

        // The focused text box's underline is a gradient, not a flat fill; its first stop is
        // the accent and the rest of the border is left alone.
        if (_resources.TryGetValue("TextControlElevationBorderFocusedBrush", out var underline)
            && underline is LinearGradientBrush gradient
            && gradient.GradientStops.Count > 0)
        {
            gradient.GradientStops[0].Color = accent;
        }

        if (remember)
            SaveName(theme.Name);
    }

    private void SetBrush(string key, Color color)
    {
        if (_resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
            brush.Color = color;
    }

    /// <summary>
    /// The Windows accent colour as the dark theme uses it for accent buttons. Light2 is the
    /// lightened variant WinUI picks in dark mode; the base colour is the fallback.
    /// </summary>
    private static Color SystemAccent()
    {
        var app = Application.Current.Resources;
        foreach (var key in new[] { "SystemAccentColorLight2", "SystemAccentColor" })
            if (app.TryGetValue(key, out var value) && value is Color color)
                return color;

        return Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
    }

    private static Color WithAlpha(Color color, double fraction) =>
        Color.FromArgb((byte)Math.Round(color.A * fraction), color.R, color.G, color.B);

    private static string? LoadSavedName()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFilePath))
                return null;

            return JsonSerializer.Deserialize<GuiSettings>(File.ReadAllText(AppPaths.SettingsFilePath))?.Theme;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A missing or corrupt settings file just means "use the default theme" — never a
            // reason to fail startup.
            return null;
        }
    }

    private static void SaveName(string name)
    {
        try
        {
            File.WriteAllText(
                AppPaths.SettingsFilePath,
                JsonSerializer.Serialize(new GuiSettings { Theme = name }, GuiSettings.JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The theme still applies for this session; it just won't be remembered.
        }
    }

    private sealed class GuiSettings
    {
        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        [JsonPropertyName("theme")]
        public string? Theme { get; set; }
    }
}
