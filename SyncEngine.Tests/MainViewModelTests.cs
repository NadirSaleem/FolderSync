using System.Text.Json;
using FolderSync.Engine;
using FolderSync.Gui;
using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// The first tests <c>MainViewModel</c> has ever had.
///
/// Two things previously made it untestable, both now parameters: it called
/// <c>DispatcherQueue.GetForCurrentThread()</c>, which only works inside a running WinUI app,
/// and it read the user's real <c>pairs.json</c> and snapshot folder. Here it gets an
/// <see cref="ImmediateUiDispatcher"/> and a temp directory, so nothing touches real config.
///
/// The behaviour worth pinning is the enabling of Run, which has been wrong before. A pair
/// that is already in sync produces an empty plan, and Run used to be disabled for it — which
/// meant such a pair could never record a snapshot. Fixed in 1.1.0.0 and verified then only by
/// driving the live GUI through UI Automation; this asserts it directly.
/// </summary>
public class MainViewModelTests : IDisposable
{
    private readonly string _root;
    private readonly string _pairsFile;
    private readonly StateStore _stateStore;

    public MainViewModelTests()
    {
        _root = Directory.CreateTempSubdirectory("fs-vm-").FullName;
        _pairsFile = Path.Combine(_root, "pairs.json");
        _stateStore = new StateStore(Path.Combine(_root, "State"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void WithNoPairsFile_StartsEmptyRatherThanThrowing()
    {
        var vm = NewViewModel();

        Assert.Empty(vm.Pairs);
        Assert.Empty(vm.Plan);
    }

    [Fact]
    public void LoadsThePairsItIsGiven_AndNotTheUsersOwn()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo), PairOnDisk("Docs", SyncMode.Sync));

        var vm = NewViewModel();

        Assert.Equal(new[] { "Photos", "Docs" }, vm.Pairs.Select(p => p.Name));
        Assert.Equal(SyncMode.Echo, vm.Pairs[0].Mode);
    }

    [Fact]
    public void Preview_IsUnavailableUntilAPairIsChecked()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));
        var vm = NewViewModel();

        Assert.False(vm.PreviewCommand.CanExecute(null));

        vm.Pairs[0].IsSelected = true;

        Assert.True(vm.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public void Run_IsUnavailableBeforeAPreview()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));
        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;

        // Nothing has been computed yet, so there is nothing to apply.
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    /// <summary>
    /// The regression from 1.1.0.0. Both sides are identical, so the plan is empty — and Run
    /// must still be offered, because running is what records the snapshot for a pair that is
    /// already in sync. Before the fix, such a pair could never get any state at all.
    /// </summary>
    [Fact]
    public async Task Run_BecomesAvailableAfterAPreviewThatFoundNothing()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "same.txt"), "identical");
        File.Copy(Path.Combine(pair.LeftPath, "same.txt"), Path.Combine(pair.RightPath, "same.txt"));
        File.SetLastWriteTimeUtc(
            Path.Combine(pair.RightPath, "same.txt"),
            File.GetLastWriteTimeUtc(Path.Combine(pair.LeftPath, "same.txt")));
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        Assert.Empty(vm.Plan);
        Assert.Contains("Already in sync", vm.StatusText);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task Preview_ListsWhatWouldChange()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "new.txt"), "only on the left");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        var row = Assert.Single(vm.Plan);
        Assert.Equal(ActionType.CopyLeftToRight, row.Type);
        Assert.Equal("new.txt", row.Path);
        Assert.Equal("Photos", row.PairName);
        Assert.Contains("1 change(s) planned", vm.StatusText);
    }

    [Fact]
    public async Task Preview_DoesNotTouchTheFoldersItInspects()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "new.txt"), "only on the left");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        Assert.Empty(Directory.GetFiles(pair.RightPath));
    }

    /// <summary>
    /// The data-loss guard from 1.1.1.0, seen from the view model. An unavailable source folder
    /// must not produce a plan to delete the other side, and Run must stay unavailable for that
    /// pair rather than offering to apply one.
    /// </summary>
    [Fact]
    public async Task Preview_WhenTheSourceIsUnavailable_PlansNothingAndKeepsRunDisabled()
    {
        var pair = PairOnDisk("Backup", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.RightPath, "precious.txt"), "irreplaceable");
        Directory.Delete(pair.LeftPath);  // the drive did not mount
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        Assert.Empty(vm.Plan);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Contains("Error scanning", vm.StatusText);
        Assert.Contains("Backup", vm.StatusText);
        Assert.True(File.Exists(Path.Combine(pair.RightPath, "precious.txt")));
    }

    [Fact]
    public async Task AConflict_IsCalledOutInTheStatus_AndLeftForTheUser()
    {
        var pair = PairOnDisk("Docs", SyncMode.Sync);
        var left = Path.Combine(pair.LeftPath, "both.txt");
        var right = Path.Combine(pair.RightPath, "both.txt");
        File.WriteAllText(left, "left version");
        File.WriteAllText(right, "a different right version");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        var row = Assert.Single(vm.Plan);
        Assert.Equal(ActionType.Conflict, row.Type);
        Assert.True(row.IsUnsettled);
        Assert.Contains("conflict(s)", vm.StatusText);
    }

    [Fact]
    public async Task Run_AppliesThePlan_AndRecordsASnapshot()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "new.txt"), "copy me");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();
        await vm.RunCommand.ExecuteAsync();

        Assert.True(File.Exists(Path.Combine(pair.RightPath, "new.txt")));
        Assert.Equal("copy me", File.ReadAllText(Path.Combine(pair.RightPath, "new.txt")));

        // A snapshot now exists, so a later deletion can be told from a file that was never there.
        var snapshot = _stateStore.Load("Photos");
        Assert.True(snapshot.Left.ContainsKey("new.txt"));
    }

    [Fact]
    public async Task Run_SettlesAConflictTheWayTheRowWasSet()
    {
        var pair = PairOnDisk("Docs", SyncMode.Sync);
        File.WriteAllText(Path.Combine(pair.LeftPath, "both.txt"), "left wins");
        File.WriteAllText(Path.Combine(pair.RightPath, "both.txt"), "right loses");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        vm.Plan[0].ResolutionIndex = (int)ConflictResolution.KeepLeft;
        await vm.RunCommand.ExecuteAsync();

        Assert.Equal("left wins", File.ReadAllText(Path.Combine(pair.RightPath, "both.txt")));
    }

    // ---- helpers ------------------------------------------------------------------------

    private MainViewModel NewViewModel() =>
        new(new ImmediateUiDispatcher(), _pairsFile, _stateStore);

    /// <summary>Creates both folders on disk and returns the pair that points at them.</summary>
    private FolderPair PairOnDisk(string name, SyncMode mode)
    {
        var left = Path.Combine(_root, name, "L");
        var right = Path.Combine(_root, name, "R");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);

        return new FolderPair { Name = name, LeftPath = left, RightPath = right, Mode = mode };
    }

    private void WritePairs(params FolderPair[] pairs) =>
        File.WriteAllText(_pairsFile, JsonSerializer.Serialize(pairs.ToList()));
}
