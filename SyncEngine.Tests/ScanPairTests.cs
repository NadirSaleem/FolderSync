using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Covers <see cref="Scanner.ScanPair"/>, which decides whether a pair is safe to scan at all.
///
/// The bug these exist for: a missing folder used to scan as an empty one. An empty side means
/// "every file that was here is gone", and Echo replays a deletion on the left as a deletion on
/// the right — so running a pair whose left side simply wasn't mounted planned to delete the
/// entire right-hand copy. Verified end to end before the fix: a left path that never existed
/// and four files on the right produced four DeleteOnRight actions.
///
/// The fix has to hold two things apart that look identical to a scan:
///   missing  — the folder isn't there, nothing can be concluded, refuse to continue
///   empty    — the folder is there and has no files, the user really did delete them, propagate
/// Over-correcting (refusing on an empty folder too) would break legitimate deletions, so both
/// directions are pinned here.
/// </summary>
public class ScanPairTests : IDisposable
{
    private readonly string _root;

    public ScanPairTests()
    {
        _root = Directory.CreateTempSubdirectory("foldersync-scanpair-").FullName;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Leaving a temp folder behind beats failing an otherwise passing run.
        }
    }

    // ---- The data-loss case -------------------------------------------------------------

    [Theory]
    [InlineData(SyncMode.Echo)]
    [InlineData(SyncMode.Contribute)]
    [InlineData(SyncMode.Sync)]
    public void MissingLeft_RefusesToScan_InEveryMode(SyncMode mode)
    {
        var left = Path.Combine(_root, "left-not-mounted");   // never created
        var right = Dir("right");
        WriteFile(right, "precious.txt");

        var ex = Assert.Throws<PairNotReadyException>(() => Scanner.ScanPair(Pair(mode, left, right)));

        Assert.Equal("left", ex.Side);
        Assert.Equal(left, ex.FolderPath);
        // The folder is absent but the temp drive plainly is not.
        Assert.False(ex.VolumeMissing);
    }

    /// <summary>
    /// The regression proper. Before the fix this exact arrangement produced one DeleteOnRight
    /// per file on the right; now no plan can be built from it at all, because the scan that
    /// would feed the plan refuses to run.
    /// </summary>
    [Fact]
    public void MissingLeft_CannotProduceADeletionPlan()
    {
        var left = Path.Combine(_root, "left-not-mounted");
        var right = Dir("right");
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
            WriteFile(right, name);

        var pair = Pair(SyncMode.Echo, left, right);

        Assert.Throws<PairNotReadyException>(() => Scanner.ScanPair(pair));

        // And the files are all still there — a refused scan touches nothing.
        Assert.Equal(3, Directory.GetFiles(right).Length);
    }

    [Fact]
    public void MissingLeft_SaysSoWithoutBlamingTheDrive_WhenTheDriveIsFine()
    {
        var left = Path.Combine(_root, "left-not-mounted");
        var ex = Assert.Throws<PairNotReadyException>(
            () => Scanner.ScanPair(Pair(SyncMode.Echo, left, Dir("right"))));

        Assert.Contains("doesn't exist", ex.Message);
        Assert.Contains("nothing was changed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnreachableVolume_IsReportedAsTheDriveRatherThanTheFolder()
    {
        var unmounted = UnmountedDriveRoot();
        if (unmounted is null)
            return; // Every letter in use: nothing to test against, and nothing to assert.

        var left = Path.Combine(unmounted, "some", "folder");
        var ex = Assert.Throws<PairNotReadyException>(
            () => Scanner.ScanPair(Pair(SyncMode.Echo, left, Dir("right"))));

        Assert.True(ex.VolumeMissing);
        Assert.Contains("drive or share", ex.Message);
    }

    // ---- Not over-correcting ------------------------------------------------------------

    /// <summary>
    /// A folder that exists and is empty means its files really were deleted. That has to keep
    /// propagating, or the fix above would quietly disable deletion handling altogether.
    /// </summary>
    [Fact]
    public void EmptyButPresentLeft_ScansFine_AndStillPlansDeletions()
    {
        var left = Dir("left");      // exists, no files
        var right = Dir("right");
        WriteFile(right, "gone-from-left.txt");

        var pair = Pair(SyncMode.Echo, left, right);
        var (scannedLeft, scannedRight) = Scanner.ScanPair(pair);

        Assert.Empty(scannedLeft);
        Assert.Single(scannedRight);

        var plan = DiffEngine.BuildPlan(pair, scannedLeft, scannedRight, TestData.Snapshot());
        var action = Assert.Single(plan);
        Assert.Equal(ActionType.DeleteOnRight, action.Type);
        Assert.Equal("gone-from-left.txt", action.RelativePath);
    }

    // ---- A destination that doesn't exist yet -------------------------------------------

    [Theory]
    [InlineData(SyncMode.Echo)]
    [InlineData(SyncMode.Contribute)]
    public void MissingRight_IsFineForADestination_AndEverythingCopiesIn(SyncMode mode)
    {
        var left = Dir("left");
        WriteFile(left, "new.txt");
        var right = Path.Combine(_root, "right-never-created");

        var pair = Pair(mode, left, right);
        var (scannedLeft, scannedRight) = Scanner.ScanPair(pair);

        Assert.Single(scannedLeft);
        Assert.Empty(scannedRight);

        var plan = DiffEngine.BuildPlan(pair, scannedLeft, scannedRight, TestData.Snapshot());
        var action = Assert.Single(plan);
        Assert.Equal(ActionType.CopyLeftToRight, action.Type);
    }

    /// <summary>
    /// Sync builds its plan from both sides, so neither is a mere destination: a right that is
    /// absent rather than empty would propagate deletions leftward that nobody made.
    /// </summary>
    [Fact]
    public void MissingRight_IsRefusedInSyncMode()
    {
        var left = Dir("left");
        WriteFile(left, "a.txt");
        var right = Path.Combine(_root, "right-never-created");

        var ex = Assert.Throws<PairNotReadyException>(() => Scanner.ScanPair(Pair(SyncMode.Sync, left, right)));

        Assert.Equal("right", ex.Side);
        Assert.Equal(right, ex.FolderPath);
    }

    [Fact]
    public void MissingRight_IsRefusedForEcho_WhenItsVolumeIsAlsoGone()
    {
        var unmounted = UnmountedDriveRoot();
        if (unmounted is null)
            return;

        var left = Dir("left");
        WriteFile(left, "a.txt");

        var ex = Assert.Throws<PairNotReadyException>(
            () => Scanner.ScanPair(Pair(SyncMode.Echo, left, Path.Combine(unmounted, "backup"))));

        Assert.Equal("right", ex.Side);
        Assert.True(ex.VolumeMissing);
    }

    // ---- Ordinary case ------------------------------------------------------------------

    [Fact]
    public void BothSidesPresent_ScansBoth_AndCountsFilesFromEachSide()
    {
        var left = Dir("left");
        var right = Dir("right");
        WriteFile(left, "a.txt");
        WriteFile(left, "b.txt");
        WriteFile(right, "a.txt");

        var scanned = 0;
        var (scannedLeft, scannedRight) = Scanner.ScanPair(
            Pair(SyncMode.Echo, left, right), onFileScanned: () => scanned++);

        Assert.Equal(2, scannedLeft.Count);
        Assert.Single(scannedRight);
        Assert.Equal(3, scanned);
    }

    [Fact]
    public void Cancellation_StillPropagates()
    {
        var left = Dir("left");
        var right = Dir("right");
        WriteFile(left, "a.txt");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => Scanner.ScanPair(Pair(SyncMode.Echo, left, right), cancellationToken: cts.Token));
    }

    // ---- helpers ------------------------------------------------------------------------

    /// <summary>
    /// Root of a drive letter nothing is mounted on, for testing "the disk isn't there" as
    /// distinct from "the folder isn't there". Searched rather than assumed, and null if this
    /// machine really has every letter in use.
    /// </summary>
    private static string? UnmountedDriveRoot()
    {
        for (var c = 'Z'; c >= 'D'; c--)
        {
            var root = $"{c}:\\";
            if (!Directory.Exists(root))
                return root;
        }

        return null;
    }

    private static FolderPair Pair(SyncMode mode, string left, string right) =>
        new() { Name = "test", LeftPath = left, RightPath = right, Mode = mode };

    private string Dir(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteFile(string dir, string name) =>
        File.WriteAllText(Path.Combine(dir, name), $"contents of {name}");
}
