using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Direct tests for the one component that actually changes the user's files.
///
/// Everything else in the engine decides what *should* happen: Scanner reads, DiffEngine
/// plans, ConflictResolver chooses. ActionExecutor is where a wrong answer costs data, and
/// it was the least covered part of the codebase — <see cref="CancellationTests"/> exercised
/// a left-to-right copy and the cancellation paths, which left the delete paths, the
/// right-to-left direction, conflict handling and all of the error handling untested.
///
/// Deletions matter most. Nothing else in the suite proved that DeleteOnRight deletes on the
/// right rather than the left: a transposed argument would have passed every test here
/// before this file existed, and would have quietly destroyed the source folder.
/// </summary>
public class ActionExecutorTests : IDisposable
{
    private readonly string _left;
    private readonly string _right;
    private readonly FolderPair _pair;

    public ActionExecutorTests()
    {
        _left = Directory.CreateTempSubdirectory("fs-exec-L-").FullName;
        _right = Directory.CreateTempSubdirectory("fs-exec-R-").FullName;
        _pair = new FolderPair { Name = "test", LeftPath = _left, RightPath = _right, Mode = SyncMode.Sync };
    }

    public void Dispose()
    {
        Clear(_left);
        Clear(_right);

        static void Clear(string root)
        {
            // Tests that set the read-only attribute would otherwise block the cleanup.
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    // ---- direction: the argument order that would destroy data if transposed -------------

    [Fact]
    public void CopyLeftToRight_WritesOnTheRight_AndLeavesTheLeftAlone()
    {
        Write(_left, "a.txt", "from the left");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "a.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.Equal("from the left", Read(_right, "a.txt"));
        Assert.Equal("from the left", Read(_left, "a.txt"));
    }

    [Fact]
    public void CopyRightToLeft_WritesOnTheLeft_AndLeavesTheRightAlone()
    {
        Write(_right, "a.txt", "from the right");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyRightToLeft, "a.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.Equal("from the right", Read(_left, "a.txt"));
        Assert.Equal("from the right", Read(_right, "a.txt"));
    }

    [Fact]
    public void DeleteOnRight_DeletesOnTheRight_AndNotTheLeft()
    {
        Write(_left, "a.txt", "keep me");
        Write(_right, "a.txt", "delete me");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnRight, "a.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.False(File.Exists(Path.Combine(_right, "a.txt")));
        Assert.True(File.Exists(Path.Combine(_left, "a.txt")));
    }

    [Fact]
    public void DeleteOnLeft_DeletesOnTheLeft_AndNotTheRight()
    {
        Write(_left, "a.txt", "delete me");
        Write(_right, "a.txt", "keep me");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnLeft, "a.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.False(File.Exists(Path.Combine(_left, "a.txt")));
        Assert.True(File.Exists(Path.Combine(_right, "a.txt")));
    }

    // ---- conflicts are reported, never applied ------------------------------------------

    [Fact]
    public void Conflict_IsCountedAndNothingIsTouched()
    {
        Write(_left, "both.txt", "left version");
        Write(_right, "both.txt", "right version");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.Conflict, "both.txt")]);

        Assert.Equal(1, result.Conflicts);
        Assert.Equal(0, result.Applied);
        Assert.Equal("left version", Read(_left, "both.txt"));
        Assert.Equal("right version", Read(_right, "both.txt"));
    }

    [Fact]
    public void Conflict_DoesNotReachTheProgressCallback()
    {
        // onBeforeApply drives the UI's "now copying X" text. A conflict is not being
        // applied, so announcing it would be a lie.
        Write(_left, "a.txt", "a");
        var announced = new List<string>();

        ActionExecutor.Apply(
            _pair,
            [Action(ActionType.Conflict, "c.txt"), Action(ActionType.CopyLeftToRight, "a.txt")],
            a => announced.Add(a.RelativePath));

        Assert.Equal(["a.txt"], announced);
    }

    [Fact]
    public void ConflictsAndRealActions_AreCountedSeparately()
    {
        Write(_left, "copy.txt", "x");
        Write(_right, "gone.txt", "y");

        var result = ActionExecutor.Apply(_pair,
        [
            Action(ActionType.CopyLeftToRight, "copy.txt"),
            Action(ActionType.Conflict, "c1.txt"),
            Action(ActionType.DeleteOnRight, "gone.txt"),
            Action(ActionType.Conflict, "c2.txt")
        ]);

        Assert.Equal(2, result.Applied);
        Assert.Equal(2, result.Conflicts);
        Assert.Equal(0, result.Failed);
        Assert.Empty(result.Errors);
    }

    // ---- paths ---------------------------------------------------------------------------

    [Fact]
    public void Copy_CreatesMissingDestinationDirectories()
    {
        Write(_left, Path.Combine("one", "two", "deep.txt"), "nested");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "one/two/deep.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.Equal("nested", Read(_right, Path.Combine("one", "two", "deep.txt")));
    }

    [Fact]
    public void Copy_AcceptsTheForwardSlashesThePlanUses()
    {
        // Scanner and DiffEngine speak in forward slashes regardless of platform; the
        // executor is where they have to become real Windows paths.
        Write(_left, Path.Combine("sub", "a.txt"), "slashes");

        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "sub/a.txt")]);

        Assert.True(File.Exists(Path.Combine(_right, "sub", "a.txt")));
    }

    [Fact]
    public void Delete_AcceptsTheForwardSlashesThePlanUses()
    {
        Write(_right, Path.Combine("sub", "a.txt"), "doomed");

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnRight, "sub/a.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.False(File.Exists(Path.Combine(_right, "sub", "a.txt")));
    }

    [Fact]
    public void Delete_LeavesTheContainingFolderInPlace()
    {
        Write(_right, Path.Combine("sub", "a.txt"), "doomed");

        ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnRight, "sub/a.txt")]);

        Assert.True(Directory.Exists(Path.Combine(_right, "sub")));
    }

    // ---- overwriting ---------------------------------------------------------------------

    [Fact]
    public void Copy_ReplacesAnExistingDestination()
    {
        Write(_left, "a.txt", "new content");
        Write(_right, "a.txt", "stale content that is rather longer");

        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "a.txt")]);

        Assert.Equal("new content", Read(_right, "a.txt"));
    }

    [Fact]
    public void Copy_CarriesTheSourceAttributesOver()
    {
        // The next scan compares size and timestamp; a copy that reset either would look
        // like a fresh edit and be copied again on every run.
        Write(_left, "ro.txt", "read only");
        File.SetAttributes(Path.Combine(_left, "ro.txt"), FileAttributes.ReadOnly);

        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "ro.txt")]);

        Assert.True(File.GetAttributes(Path.Combine(_right, "ro.txt")).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void Copy_LeavesNoTempFileBehind()
    {
        Write(_left, "a.txt", "x");

        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "a.txt")]);

        Assert.Empty(Directory.GetFiles(_right, "*" + Scanner.TempFileSuffix, SearchOption.AllDirectories));
    }

    // ---- failures: one bad file must not abandon the rest of the run ---------------------

    [Fact]
    public void Copy_WithMissingSource_IsReportedAndSkipped()
    {
        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "not-there.txt")]);

        Assert.Equal(0, result.Applied);
        Assert.Equal(1, result.Failed);
        Assert.Equal("not-there.txt", Assert.Single(result.Errors).RelativePath);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public void Copy_WithMissingSource_LeavesNoTempFileBehind()
    {
        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "not-there.txt")]);

        Assert.Empty(Directory.GetFiles(_right, "*" + Scanner.TempFileSuffix, SearchOption.AllDirectories));
    }

    [Fact]
    public void AFailedAction_DoesNotStopTheOnesAfterIt()
    {
        // A single unreadable file in a large pair must not abandon the rest of the run.
        Write(_left, "first.txt", "1");
        Write(_left, "third.txt", "3");

        var result = ActionExecutor.Apply(_pair,
        [
            Action(ActionType.CopyLeftToRight, "first.txt"),
            Action(ActionType.CopyLeftToRight, "missing.txt"),
            Action(ActionType.CopyLeftToRight, "third.txt")
        ]);

        Assert.Equal(2, result.Applied);
        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(Path.Combine(_right, "first.txt")));
        Assert.True(File.Exists(Path.Combine(_right, "third.txt")));
    }

    [Fact]
    public void Copy_WithTheSourceHeldOpenExclusively_IsReportedAndSkipped()
    {
        Write(_left, "locked.txt", "busy");
        using var hold = new FileStream(Path.Combine(_left, "locked.txt"),
            FileMode.Open, FileAccess.Read, FileShare.None);

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "locked.txt")]);

        Assert.Equal(1, result.Failed);
        Assert.Equal("locked.txt", Assert.Single(result.Errors).RelativePath);
        Assert.False(File.Exists(Path.Combine(_right, "locked.txt")));
    }

    [Fact]
    public void Delete_OfAFileAlreadyGone_SucceedsQuietly()
    {
        // The plan is built from a scan taken moments earlier; something else may have
        // removed the file in between. The end state is the one asked for, so this is not
        // an error — reporting it would train the user to ignore the error list.
        var result = ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnRight, "vanished.txt")]);

        Assert.Equal(1, result.Applied);
        Assert.Equal(0, result.Failed);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Errors_NameTheFileAndTheReason()
    {
        // This list is shown to the user, one line per file. A path with no explanation, or
        // an explanation with no path, is no use when a run reports a dozen of them.
        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "folder/gone.txt")]);

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "folder/gone.txt")]);

        var error = Assert.Single(result.Errors);
        Assert.Equal("folder/gone.txt", error.RelativePath);
        Assert.NotEmpty(error.Message);

        // The one-line form the CLI prints, and the fallback the GUI uses when a cancelled
        // run leaves no list to show the failures in.
        Assert.StartsWith("folder/gone.txt: ", error.ToString());
        Assert.True(error.ToString().Length > "folder/gone.txt: ".Length, "the reason is missing");
    }

    // ---- read-only destinations -----------------------------------------------------------
    //
    // These pin current behaviour rather than assert an ideal. A read-only file on the
    // destination side cannot be replaced or removed, so the run reports it and moves on.
    // That is the safe half of the trade: FolderSync never quietly clears an attribute the
    // user may have set on purpose, and never half-writes the file. The cost is that in Echo
    // mode such a pair never converges — the same file is reported every single run, because
    // the plan keeps asking for a change that cannot be made. Worth revisiting; the point of
    // the tests is that if the behaviour ever changes, it changes on purpose.

    [Fact]
    public void Copy_OverAReadOnlyDestination_FailsWithoutDamagingIt()
    {
        Write(_left, "a.txt", "new");
        Write(_right, "a.txt", "old");
        File.SetAttributes(Path.Combine(_right, "a.txt"), FileAttributes.ReadOnly);

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "a.txt")]);

        Assert.Equal(0, result.Applied);
        Assert.Equal(1, result.Failed);
        Assert.Equal("a.txt", Assert.Single(result.Errors).RelativePath);
        Assert.Equal("old", Read(_right, "a.txt"));
        Assert.Empty(Directory.GetFiles(_right, "*" + Scanner.TempFileSuffix));
    }

    [Fact]
    public void Delete_OfAReadOnlyFile_FailsAndLeavesItThere()
    {
        Write(_right, "d.txt", "protected");
        File.SetAttributes(Path.Combine(_right, "d.txt"), FileAttributes.ReadOnly);

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.DeleteOnRight, "d.txt")]);

        Assert.Equal(0, result.Applied);
        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(Path.Combine(_right, "d.txt")));
    }

    // ---- nothing to do -------------------------------------------------------------------

    [Fact]
    public void AnEmptyPlan_DoesNothingAndReportsNothing()
    {
        var result = ActionExecutor.Apply(_pair, []);

        Assert.Equal(0, result.Applied);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, result.Conflicts);
        Assert.False(result.Cancelled);
        Assert.Empty(result.Errors);
        Assert.Empty(Directory.GetFiles(_left));
        Assert.Empty(Directory.GetFiles(_right));
    }

    [Fact]
    public void AlreadyCancelled_AppliesNothingAtAll()
    {
        Write(_left, "a.txt", "x");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "a.txt")], null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(0, result.Applied);
        Assert.False(File.Exists(Path.Combine(_right, "a.txt")));
    }

    // ---- progress ------------------------------------------------------------------------

    [Fact]
    public void EveryAppliedAction_IsAnnouncedBeforeItHappens()
    {
        Write(_left, "a.txt", "a");
        Write(_right, "b.txt", "b");
        var announcedWhileAbsent = new List<string>();

        ActionExecutor.Apply(_pair,
            [Action(ActionType.CopyLeftToRight, "a.txt"), Action(ActionType.DeleteOnRight, "b.txt")],
            a =>
            {
                // "Copying a.txt" must appear before a.txt exists on the right, not after.
                if (a.Type == ActionType.CopyLeftToRight && !File.Exists(Path.Combine(_right, a.RelativePath)))
                    announcedWhileAbsent.Add(a.RelativePath);
                if (a.Type == ActionType.DeleteOnRight && File.Exists(Path.Combine(_right, a.RelativePath)))
                    announcedWhileAbsent.Add(a.RelativePath);
            });

        Assert.Equal(["a.txt", "b.txt"], announcedWhileAbsent);
    }

    [Fact]
    public void AFailingAction_IsStillAnnounced()
    {
        var announced = new List<string>();

        ActionExecutor.Apply(_pair, [Action(ActionType.CopyLeftToRight, "missing.txt")],
            a => announced.Add(a.RelativePath));

        Assert.Equal(["missing.txt"], announced);
    }

    // ---- helpers -------------------------------------------------------------------------

    private static SyncAction Action(ActionType type, string relativePath) =>
        new() { Type = type, RelativePath = relativePath, Reason = "test" };

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath));

    [Fact]
    public void Failed_CountsExactlyTheErrorsReported()
    {
        // These were a counter and a list, incremented side by side in the same catch. They
        // could not disagree without a bug, but callers reported both — "skipped 3" and
        // "3 error(s)" in one sentence, which reads as six problems. Failed is now derived
        // from the list, so the two cannot be told apart because they are one thing.
        Write(_left, "one.txt", "a");
        Write(_left, "two.txt", "b");
        using var holdOne = new FileStream(Path.Combine(_left, "one.txt"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        using var holdTwo = new FileStream(Path.Combine(_left, "two.txt"),
            FileMode.Open, FileAccess.Read, FileShare.None);

        var result = ActionExecutor.Apply(_pair,
        [
            Action(ActionType.CopyLeftToRight, "one.txt"),
            Action(ActionType.CopyLeftToRight, "two.txt")
        ]);

        Assert.Equal(2, result.Failed);
        Assert.Equal(result.Errors.Count, result.Failed);
    }

}
