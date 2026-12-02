using Windows.UI;

namespace FolderSync.Gui;

/// <summary>
/// One colour scheme for the window. Every theme is dark — only the hue changes — so the
/// text and control colours that come from the system's dark theme still read against them.
/// </summary>
public sealed class AppTheme
{
    /// <summary>Shown in the Theme menu and stored in settings.json.</summary>
    public required string Name { get; init; }

    /// <summary>The detail pane on the right, and the selected pair in the list on the left.</summary>
    public required Color Pane { get; init; }

    /// <summary>The pair list's panel, a shade darker than <see cref="Pane"/>.</summary>
    public required Color Sidebar { get; init; }

    /// <summary>
    /// The accent used by the Run button, focus underlines and checkboxes. Null means
    /// "keep the Windows accent colour", which is what Blue — the original look — does.
    /// </summary>
    public Color? Accent { get; init; }

    /// <summary>The themes offered, in menu order. The first is the default for a fresh install.</summary>
    public static IReadOnlyList<AppTheme> All { get; } =
    [
        new AppTheme { Name = "Blue",   Pane = Hex("#14284C"), Sidebar = Hex("#0A1930") },
        new AppTheme { Name = "Purple", Pane = Hex("#2A1A47"), Sidebar = Hex("#180C2B"), Accent = Hex("#8B5CF0") },
        new AppTheme { Name = "Green",  Pane = Hex("#15321F"), Sidebar = Hex("#0B1E13"), Accent = Hex("#2F9150") },
        new AppTheme { Name = "Grey",   Pane = Hex("#2C3138"), Sidebar = Hex("#191C21"), Accent = Hex("#7A8694") },
    ];

    public static AppTheme Default => All[0];

    /// <summary>The theme with this name, or <see cref="Default"/> if the name isn't one of ours.</summary>
    public static AppTheme ByName(string? name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Default;

    private static Color Hex(string rrggbb) => Color.FromArgb(
        0xFF,
        Convert.ToByte(rrggbb.Substring(1, 2), 16),
        Convert.ToByte(rrggbb.Substring(3, 2), 16),
        Convert.ToByte(rrggbb.Substring(5, 2), 16));
}
