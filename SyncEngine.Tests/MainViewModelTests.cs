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

    [Fact]
    public async Task RemovePair_DiscardsItsSyncHistory()
    {
        // Snapshots reach tens of megabytes on a large pair, and nothing else ever deletes
        // one: every pair removed before this existed left its history behind forever.
        var pair = PairOnDisk("Temp", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "junk.bin"), "scratch");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();
        await vm.RunCommand.ExecuteAsync();
        Assert.NotNull(_stateStore.GetLastRunUtc("Temp"));

        vm.SelectedPair = vm.Pairs[0];
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Empty(vm.Pairs);
        Assert.Null(_stateStore.GetLastRunUtc("Temp"));
    }

    [Fact]
    public async Task RemovePair_LeavesTheOtherPairsHistoryAlone()
    {
        var keep = PairOnDisk("Keep", SyncMode.Echo);
        var drop = PairOnDisk("Drop", SyncMode.Echo);
        WritePairs(keep, drop);
        _stateStore.Save("Keep", SnapshotOf("keep.txt"));
        _stateStore.Save("Drop", SnapshotOf("drop.txt"));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs.Single(p => p.Name == "Drop");
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Null(_stateStore.GetLastRunUtc("Drop"));
        Assert.Contains("keep.txt", _stateStore.Load("Keep").Left.Keys);
    }

    [Fact]
    public async Task RemovePair_NeverRun_RemovesItWithoutComplaining()
    {
        WritePairs(PairOnDisk("Fresh", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Empty(vm.Pairs);
        Assert.DoesNotContain("couldn't", vm.StatusText);
    }

    [Fact]
    public async Task RemovePair_KeepsHistoryASecondPairOfTheSameNameIsStillUsing()
    {
        // Two pairs really can end up sharing a name, and therefore a snapshot. Rename one
        // pair to match another: the rename is refused so it keeps its old SavedName, but
        // pairs.json is written from Name, so the file now holds two pairs called the same
        // thing. On the next launch both load with that name and both read the same snapshot.
        // Removing one of them must not take the other's history with it.
        var first = PairOnDisk("Shared", SyncMode.Echo);
        var second = new FolderPair
        {
            Name = "Shared",
            LeftPath = Path.Combine(_root, "second", "L"),
            RightPath = Path.Combine(_root, "second", "R"),
            Mode = SyncMode.Echo
        };
        Directory.CreateDirectory(second.LeftPath);
        Directory.CreateDirectory(second.RightPath);
        WritePairs(first, second);
        _stateStore.Save("Shared", SnapshotOf("shared.txt"));

        var vm = NewViewModel();
        Assert.Equal(2, vm.Pairs.Count(p => p.SavedName == "Shared"));

        vm.SelectedPair = vm.Pairs[0];
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Single(vm.Pairs);
        Assert.Contains("shared.txt", _stateStore.Load("Shared").Left.Keys);
    }

    [Fact]
    public async Task RemovePair_UsesTheSavedName_NotAnUnsavedEdit()
    {
        // Typing a new name without saving must not make the removal look for a snapshot
        // under a name that was never written — that would leave the real one behind.
        WritePairs(PairOnDisk("Filed", SyncMode.Echo));
        _stateStore.Save("Filed", SnapshotOf("a.txt"));

        var vm = NewViewModel();
        vm.Pairs[0].Name = "Renamed but not saved";
        vm.SelectedPair = vm.Pairs[0];
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Null(_stateStore.GetLastRunUtc("Filed"));
    }

    [Fact]
    public void APairsFileFromAnOlderVersion_StillLoads()
    {
        // Every pairs.json written before the subfolders option was removed carries a
        // "Recursive" property that no longer maps to anything. System.Text.Json ignores
        // members it does not know by default, so these files keep working and quietly lose
        // the property on the next save — but "by default" is a setting somebody could
        // change, and the cost of being wrong is that nobody's pairs load at all.
        File.WriteAllText(_pairsFile, """
            [
              {
                "Name": "Music",
                "LeftPath": "D:\\Music",
                "RightPath": "Z:\\Music",
                "Mode": 0,
                "ExcludePatterns": [ "Thumbs.db" ],
                "Recursive": true
              }
            ]
            """);

        var vm = NewViewModel();

        var pair = Assert.Single(vm.Pairs);
        Assert.Equal("Music", pair.Name);
        Assert.Equal(@"D:\Music", pair.LeftPath);
        Assert.Equal(SyncMode.Echo, pair.Mode);
        Assert.Equal(["Thumbs.db"], pair.ExcludePatterns);
    }

    // ---- Save is only offered when there is something to save ----------------------------

    [Fact]
    public void Save_IsUnavailable_WithNoPairOpen()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();

        Assert.Null(vm.SelectedPair);
        Assert.False(vm.SaveEditsCommand.CanExecute(null));
    }

    [Fact]
    public void Save_IsUnavailable_OnAFreshlyOpenedPair()
    {
        // Opening a pair is not editing it. Save used to be enabled here, which meant the
        // button looked identical whether or not anything was pending.
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];

        Assert.False(vm.SaveEditsCommand.CanExecute(null));
    }

    [Fact]
    public void Save_BecomesAvailable_AsSoonAsAFieldChanges()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];
        vm.SelectedPair.Mode = SyncMode.Contribute;

        Assert.True(vm.SaveEditsCommand.CanExecute(null));
    }

    [Fact]
    public void Save_AnnouncesItselfWhenAFieldChanges()
    {
        // The button only re-reads CanExecute when the command raises the event, so without
        // this the highlight would not appear until something else poked the commands.
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];
        var raised = 0;
        vm.SaveEditsCommand.CanExecuteChanged += (_, _) => raised++;

        vm.SelectedPair.Name = "Pictures";

        Assert.True(raised > 0, "SaveEditsCommand never re-raised CanExecuteChanged");
    }

    [Fact]
    public async Task Save_GoesUnavailableAgain_OnceTheEditsAreWritten()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];
        vm.SelectedPair.Mode = SyncMode.Contribute;
        await vm.SaveEditsCommand.ExecuteAsync();

        Assert.False(vm.SaveEditsCommand.CanExecute(null));
        Assert.Equal("Saved.", vm.StatusText);
    }

    [Fact]
    public async Task Save_WritesTheEditToDisk()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];
        vm.SelectedPair.Mode = SyncMode.Contribute;
        await vm.SaveEditsCommand.ExecuteAsync();

        var onDisk = JsonSerializer.Deserialize<List<FolderPair>>(File.ReadAllText(_pairsFile))!;
        Assert.Equal(SyncMode.Contribute, Assert.Single(onDisk).Mode);
    }

    [Fact]
    public async Task AddingAPair_LeavesNothingLookingUnsaved()
    {
        // Add writes pairs.json itself, so the new pair is already saved. If it looked dirty
        // the highlight would be on from the moment a pair was created.
        var vm = NewViewModel();
        await vm.AddPairCommand.ExecuteAsync();

        Assert.False(vm.SelectedPair!.IsDirty);
        Assert.False(vm.SaveEditsCommand.CanExecute(null));
    }

    [Fact]
    public async Task RemovingAPair_LeavesTheOthersLookingSaved()
    {
        // Remove also rewrites pairs.json, which saves every remaining pair with it.
        WritePairs(PairOnDisk("Keep", SyncMode.Echo), PairOnDisk("Drop", SyncMode.Echo));

        var vm = NewViewModel();
        var keep = vm.Pairs.Single(p => p.Name == "Keep");
        keep.Mode = SyncMode.Sync;
        Assert.True(keep.IsDirty);

        vm.SelectedPair = vm.Pairs.Single(p => p.Name == "Drop");
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.False(keep.IsDirty);
        var onDisk = JsonSerializer.Deserialize<List<FolderPair>>(File.ReadAllText(_pairsFile))!;
        Assert.Equal(SyncMode.Sync, Assert.Single(onDisk).Mode);
    }

    [Fact]
    public async Task Save_AfterANameClash_StopsOfferingItself()
    {
        // The rename is refused, so the pair keeps its old SavedName for state purposes —
        // but its new name *is* in pairs.json. Save has nothing left to do, and must say so,
        // or the button stays lit forever on a pair whose edits are all written.
        var a = PairOnDisk("A", SyncMode.Echo);
        var b = PairOnDisk("B", SyncMode.Echo);
        WritePairs(a, b);
        _stateStore.Save("A", SnapshotOf("a.txt"));
        _stateStore.Save("B", SnapshotOf("b.txt"));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs.Single(p => p.Name == "B");
        vm.SelectedPair.Name = "A";
        await vm.SaveEditsCommand.ExecuteAsync();

        Assert.Contains("couldn't carry over sync history", vm.StatusText);
        Assert.False(vm.SaveEditsCommand.CanExecute(null));
    }

    // ---- helpers ------------------------------------------------------------------------

    private static PairSnapshot SnapshotOf(string file) => new()
    {
        Left = { [file] = new FileState { RelativePath = file, SizeBytes = 1, LastWriteTimeUtc = DateTime.UtcNow } },
        LastRunUtc = DateTime.UtcNow
    };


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

    [Fact]
    public async Task Run_WhenAFileFails_TheRowThatComesBackSaysWhy()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "locked.txt"), "busy");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        // Held open with no sharing, so the copy cannot read it.
        using (new FileStream(Path.Combine(pair.LeftPath, "locked.txt"),
                   FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await vm.RunCommand.ExecuteAsync();
        }

        // Run ends by rescanning, and a file that failed to copy still differs, so it comes
        // straight back into the list. Carrying the failure onto the row is the only thing
        // that tells it apart from a file that was never attempted.
        var row = Assert.Single(vm.Plan);
        Assert.Equal("locked.txt", row.Path);
        Assert.True(row.Failed);
        Assert.StartsWith("Last run failed — ", row.Reason);
        Assert.Contains("failed 1", vm.StatusText);

        // The column trims, and the end of a disk error is the half that names what went
        // wrong, so the whole message has to stay reachable somewhere.
        Assert.Equal(row.Reason, row.ReasonTooltip);

        // The column trims, and the end of a disk error is the half that names what went
        // wrong, so the whole message has to stay reachable somewhere.
        Assert.Equal(row.Reason, row.ReasonTooltip);
    }

    [Fact]
    public async Task Run_StillSaysWhatItDid_AfterTheRescanThatFollowsIt()
    {
        // Run ends by re-previewing, and a preview finishes by setting its own summary. The
        // run's result was written before that call, so it was overwritten the instant it
        // was set and what the run actually did never reached the screen at all.
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "new.txt"), "copy me");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();
        await vm.RunCommand.ExecuteAsync();

        Assert.StartsWith("Done. Applied 1, failed 0, conflicts 0.", vm.StatusText);
    }

    [Fact]
    public async Task Preview_LeavesNoFailureOnARowItNeverRan()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "new.txt"), "copy me");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        var row = Assert.Single(vm.Plan);
        Assert.False(row.Failed);
        Assert.Null(row.LastError);
        Assert.DoesNotContain("Last run failed", row.Reason);

        // Null is how the row asks for no tooltip at all: one repeating text that is already
        // fully visible would fire on every row in the list.
        Assert.Null(row.ReasonTooltip);
    }


    [Fact]
    public async Task LastRun_SurvivesTheWindowBeingClosed()
    {
        // The whole point of recording it. The plan list's failure marks are cleared by the
        // next Preview and lost outright when the window closes, so a second view model
        // over the same state folder stands in for reopening the app tomorrow.
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "ok.txt"), "copies");
        File.WriteAllText(Path.Combine(pair.LeftPath, "locked.txt"), "busy");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();

        using (new FileStream(Path.Combine(pair.LeftPath, "locked.txt"),
                   FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await vm.RunCommand.ExecuteAsync();
        }

        var reopened = NewViewModel();
        reopened.SelectedPair = reopened.Pairs[0];

        var run = reopened.SelectedPair!.LastRun;
        Assert.NotNull(run);
        Assert.Equal(1, run!.Applied);
        Assert.Equal(1, run.Failed);
        Assert.Equal("locked.txt", Assert.Single(run.Failures).RelativePath);

        Assert.True(reopened.SelectedPair.HasLastRunFailures);
        Assert.Contains("1 applied, 1 failed", reopened.SelectedPair.LastRunText);
        Assert.Contains("locked.txt", Assert.Single(reopened.SelectedPair.LastRunFailures));
    }

    [Fact]
    public async Task LastRun_OfACleanRun_OffersNothingToOpen()
    {
        var pair = PairOnDisk("Photos", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "ok.txt"), "copies");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();
        await vm.RunCommand.ExecuteAsync();

        var reopened = NewViewModel();
        reopened.SelectedPair = reopened.Pairs[0];

        Assert.False(reopened.SelectedPair!.HasLastRunFailures);
        Assert.Empty(reopened.SelectedPair.LastRunFailures);
        Assert.Contains("1 applied", reopened.SelectedPair.LastRunText);
        Assert.DoesNotContain("failed", reopened.SelectedPair.LastRunText);
    }

    [Fact]
    public void NeverRun_StillReadsAsNever()
    {
        WritePairs(PairOnDisk("Photos", SyncMode.Echo));

        var vm = NewViewModel();
        vm.SelectedPair = vm.Pairs[0];

        Assert.Null(vm.SelectedPair!.LastRun);
        Assert.False(vm.SelectedPair.HasLastRunFailures);
        Assert.Equal("Last run: never", vm.SelectedPair.LastRunText);
    }

    [Fact]
    public async Task RemovePair_DiscardsItsLastRunToo()
    {
        // Otherwise the next pair created under that name inherits it and shows a stranger's
        // run as its own.
        var pair = PairOnDisk("Temp", SyncMode.Echo);
        File.WriteAllText(Path.Combine(pair.LeftPath, "ok.txt"), "copies");
        WritePairs(pair);

        var vm = NewViewModel();
        vm.Pairs[0].IsSelected = true;
        await vm.PreviewCommand.ExecuteAsync();
        await vm.RunCommand.ExecuteAsync();
        Assert.NotNull(_stateStore.LoadRunSummary("Temp"));

        vm.SelectedPair = vm.Pairs[0];
        await vm.RemovePairCommand.ExecuteAsync();

        Assert.Null(_stateStore.LoadRunSummary("Temp"));
    }

}
