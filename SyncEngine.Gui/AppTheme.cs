using Windows.UI;

namespace FolderSync.Gui;

/// <summary>
/// One colour scheme for the window. Every theme is dark — only the hue changes — so the
/// text and control colours that come from the system's dark theme still read against them.
/// That holds without qualification for the first four. Aqua and Orange sit much lighter, at
/// the limit of what white text can take, and their dimmest text role falls below 4.5:1; see
/// the note on them below before adding anything lighter still.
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

        // Aqua and Orange take their hues off the two folders in the app icon: Aqua from the
        // front folder where its ramp crosses blue into green, Orange from the third stop of
        // the back folder's ramp. Both panes are deliberately far lighter than the four above,
        // and the accents are those icon stops pushed brighter so they still stand off them.
        //
        // The thing to know before touching these: WinUI writes body text as white at a fixed
        // alpha per role, not pure white, so a pane has a contrast ceiling per role rather than
        // one overall. Against 4.5:1 these two do not clear every role, which is deliberate and
        // not an oversight:
        //
        //            heading  body  labels  hint  path label under each pair
        //   Aqua        4.5    4.1    3.5    3.1    2.9      (pane is at the pure-white limit)
        //   Orange      5.6    5.0    4.1    3.6    3.3
        //
        // Orange sits a step darker than Aqua on purpose, which is what buys it a body row above
        // the line. The sidebar is never the constraint -- it stays ~2.3x darker than its pane
        // and clears everything. If either ever needs to behave like the other four, #175954 /
        // #0E3937 and #942B0B / #621E08 are the same hues at the depth where every role clears.
        new AppTheme { Name = "Aqua",   Pane = Hex("#22847C"), Sidebar = Hex("#165754"), Accent = Hex("#C6EAE5") },
        new AppTheme { Name = "Orange", Pane = Hex("#BE370E"), Sidebar = Hex("#7F270A"), Accent = Hex("#F8C28C") },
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
