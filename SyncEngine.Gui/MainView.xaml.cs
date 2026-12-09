using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using FolderSync.Engine;

namespace FolderSync.Gui;

public sealed partial class MainView : UserControl
{
    private readonly Window _owner;
    private readonly ThemeController _theme;

    // Built here rather than inside the view model so the view model stays free of WinUI and
    // of the real config paths — which is what makes it testable. This runs on the UI thread,
    // which DispatcherQueueUiDispatcher requires.
    public MainViewModel ViewModel { get; } = new(
        new DispatcherQueueUiDispatcher(),
        AppPaths.PairsFilePath,
        new StateStore());

    /// <summary>Bound to the mode ComboBox — every value of the SyncMode enum.</summary>
    public SyncMode[] SyncModes { get; } = Enum.GetValues<SyncMode>();

    /// <param name="owner">
    /// The hosting Window. Needed only for the folder pickers below — WinUI 3's
    /// picker APIs require a real HWND, which a UserControl doesn't have on its own.
    /// </param>
    public MainView(Window owner)
    {
        _owner = owner;
        InitializeComponent();

        _theme = new ThemeController(Resources);
        _theme.ApplySaved();
        BuildAppearanceOptions();
        VersionText.Text = $"FolderSync {AppVersion()}";
    }

    /// <summary>
    /// The release version, as stamped into the assembly by the build. It matches the MSI's
    /// ProductVersion because FsyncInstaller\build.ps1 takes both from &lt;Version&gt; in the
    /// .csproj — so what this shows is what Windows reports for the installed package.
    /// </summary>
    private static string AppVersion()
    {
        var version = typeof(MainView).Assembly.GetName().Version;

        // A build that somehow carries no version shouldn't put "1.0.0.0" in front of the
        // user as though it were real — that number used to be what every build reported.
        return version is null ? "(unknown version)" : version.ToString();
    }

    /// <summary>
    /// Fills Settings &gt; Appearance from <see cref="AppTheme.All"/>, so adding a theme there is
    /// all it takes to get an option for it.
    /// </summary>
    private void BuildAppearanceOptions()
    {
        foreach (var theme in AppTheme.All)
            ThemeChoice.Items.Add(theme.Name);

        ThemeChoice.SelectedIndex = AppTheme.All.ToList().IndexOf(_theme.Current);
        ThemeChoice.SelectionChanged += Theme_SelectionChanged;
    }

    /// <summary>
    /// Applies the theme as soon as it's picked, so the window behind the dialog shows the
    /// choice while it's still open and Close has nothing to commit.
    /// </summary>
    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeChoice.SelectedItem is not string name)
            return;

        // RadioButtons raises this once its options are realised, which is after the initial
        // selection above was set — so ignore a "change" to the theme already in use rather
        // than re-saving on every launch.
        var theme = AppTheme.ByName(name);
        if (!ReferenceEquals(theme, _theme.Current))
            _theme.Apply(theme);
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        // A dialog needs to be told which window's content to appear over; a UserControl's
        // XamlRoot is the one it's hosted in.
        SettingsDialog.XamlRoot = XamlRoot;
        await SettingsDialog.ShowAsync();
    }

    private async void BrowseLeft_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null && ViewModel.SelectedPair is not null)
            ViewModel.SelectedPair.LeftPath = path;
    }

    private async void BrowseRight_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null && ViewModel.SelectedPair is not null)
            ViewModel.SelectedPair.RightPath = path;
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };
        picker.FileTypeFilter.Add("*");

        // WinUI 3 desktop apps aren't tied to a CoreWindow, so pickers need the
        // underlying HWND explicitly — this is the standard incantation for it.
        var hwnd = WindowNative.GetWindowHandle(_owner);
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
