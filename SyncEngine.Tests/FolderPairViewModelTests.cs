using FolderSync.Engine;
using FolderSync.Gui;
using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// The first tests for <c>FolderPairViewModel</c>. The README named this one specifically as a
/// gap: saving rewrites *every* pair through <see cref="FolderPairViewModel.ToFolderPair"/>, so
/// anything this wrapper fails to carry is erased from pairs.json on the next save — silently,
/// and for pairs the user never touched. Excludes and the recursive flag are the fields most
/// easily dropped, because neither is visible on the main list.
/// </summary>
public class FolderPairViewModelTests
{
    [Fact]
    public void RoundTrip_CarriesEveryFieldBack()
    {
        var original = new FolderPair
        {
            Name = "Photos",
            LeftPath = @"D:\Photos",
            RightPath = @"Z:\Photos",
            Mode = SyncMode.Contribute,
            ExcludePatterns = ["*.tmp", "Thumbs.db", "node_modules"],
            Recursive = false
        };

        var round = new FolderPairViewModel(original).ToFolderPair();

        Assert.Equal(original.Name, round.Name);
        Assert.Equal(original.LeftPath, round.LeftPath);
        Assert.Equal(original.RightPath, round.RightPath);
        Assert.Equal(original.Mode, round.Mode);
        Assert.Equal(original.ExcludePatterns, round.ExcludePatterns);
        Assert.Equal(original.Recursive, round.Recursive);
    }

    /// <summary>
    /// The specific loss the README warned about: opening a pair with excludes and saving it
    /// without touching them must not clear them.
    /// </summary>
    [Fact]
    public void SavingWithoutEditingExcludes_DoesNotEraseThem()
    {
        var vm = new FolderPairViewModel(new FolderPair
        {
            Name = "Photos",
            LeftPath = "L",
            RightPath = "R",
            ExcludePatterns = ["*.tmp", "Thumbs.db"]
        });

        // Edit something else entirely, as a user renaming a pair would.
        vm.Name = "Photos (archive)";

        Assert.Equal(new[] { "*.tmp", "Thumbs.db" }, vm.ToFolderPair().ExcludePatterns);
    }

    [Fact]
    public void ToFolderPair_CopiesTheExcludes_RatherThanSharingTheList()
    {
        var vm = new FolderPairViewModel(new FolderPair
        {
            Name = "Photos", LeftPath = "L", RightPath = "R", ExcludePatterns = ["*.tmp"]
        });

        var snapshot = vm.ToFolderPair();
        vm.ExcludePatternsText = "*.bak";

        // A shared list would make the already-saved pair change under the caller's feet.
        Assert.Equal(new[] { "*.tmp" }, snapshot.ExcludePatterns);
    }

    [Theory]
    [InlineData("*.tmp\nThumbs.db", new[] { "*.tmp", "Thumbs.db" })]
    [InlineData("*.tmp\r\nThumbs.db", new[] { "*.tmp", "Thumbs.db" })]
    // A trailing newline left while typing must not become an empty pattern, which would
    // otherwise be written to pairs.json and match who knows what.
    [InlineData("*.tmp\n", new[] { "*.tmp" })]
    [InlineData("*.tmp\n\n\nThumbs.db", new[] { "*.tmp", "Thumbs.db" })]
    [InlineData("  *.tmp  \n  Thumbs.db  ", new[] { "*.tmp", "Thumbs.db" })]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    public void ExcludePatternsText_ParsesOnePatternPerLine(string text, string[] expected)
    {
        var vm = NewViewModel();

        vm.ExcludePatternsText = text;

        Assert.Equal(expected, vm.ExcludePatterns);
        Assert.Equal(expected, vm.ToFolderPair().ExcludePatterns);
    }

    [Fact]
    public void ExcludePatternsText_RoundTripsThroughTheEditBox()
    {
        var vm = NewViewModel();
        vm.ExcludePatternsText = "*.tmp" + Environment.NewLine + "Thumbs.db";

        // What the box shows must re-parse to the same patterns, or an untouched save drifts.
        var reparsed = NewViewModel();
        reparsed.ExcludePatternsText = vm.ExcludePatternsText;

        Assert.Equal(vm.ExcludePatterns, reparsed.ExcludePatterns);
    }

    [Fact]
    public void EditingAField_NotifiesTheBindings()
    {
        var vm = NewViewModel();
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        vm.Name = "Renamed";
        vm.IsSelected = true;
        vm.Recursive = false;

        Assert.Contains(nameof(FolderPairViewModel.Name), changed);
        Assert.Contains(nameof(FolderPairViewModel.IsSelected), changed);
        Assert.Contains(nameof(FolderPairViewModel.Recursive), changed);
    }

    [Fact]
    public void SettingTheSameValue_RaisesNothing()
    {
        var vm = NewViewModel();
        vm.Name = "Photos";
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        vm.Name = "Photos";
        vm.ExcludePatternsText = vm.ExcludePatternsText;

        Assert.Empty(changed);
    }

    /// <summary>
    /// SavedName is the state-store key, so it has to stay put while Name is edited — the
    /// snapshot belongs to the old name until the rename is actually saved.
    /// </summary>
    [Fact]
    public void RenamingDoesNotMoveSavedName()
    {
        var vm = NewViewModel();

        vm.Name = "Something else";

        Assert.Equal("Photos", vm.SavedName);
    }

    [Fact]
    public void Summary_ShowsBothSides()
    {
        var vm = new FolderPairViewModel(new FolderPair
        {
            Name = "Photos", LeftPath = @"D:\Photos", RightPath = @"Z:\Photos"
        });

        Assert.Contains(@"D:\Photos", vm.Summary);
        Assert.Contains(@"Z:\Photos", vm.Summary);
    }

    private static FolderPairViewModel NewViewModel() => new(new FolderPair
    {
        Name = "Photos",
        LeftPath = "L",
        RightPath = "R"
    });
}
