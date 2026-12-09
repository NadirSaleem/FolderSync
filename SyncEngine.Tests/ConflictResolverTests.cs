using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Conflicts are the one thing the diff engine refuses to decide. These cover what each
/// resolution does with the two shapes a conflict comes in — both sides edited, and one side
/// edited while the other deleted — and which ones honestly can't be settled without a human.
/// </summary>
public class ConflictResolverTests : IDisposable
{
    private readonly string _root;
    private readonly FolderPair _pair;

    public ConflictResolverTests()
    {
        _root = Directory.CreateTempSubdirectory("foldersync-conflict-").FullName;
        Directory.CreateDirectory(Path.Combine(_root, "left"));
        Directory.CreateDirectory(Path.Combine(_root, "right"));
        _pair = new FolderPair
        {
            Name = "Pair",
            LeftPath = Path.Combine(_root, "left"),
            RightPath = Path.Combine(_root, "right"),
            Mode = SyncMode.Sync
        };
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Ask_ChangesNothing()
    {
        WriteBoth();

        Assert.Null(ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.Ask));
    }

    [Theory]
    [InlineData(ConflictResolution.KeepLeft, ActionType.CopyLeftToRight)]
    [InlineData(ConflictResolution.KeepRight, ActionType.CopyRightToLeft)]
    public void BothEdited_CopiesTheChosenSideOverTheOther(
        ConflictResolution resolution, ActionType expected)
    {
        WriteBoth();

        var action = ConflictResolver.Resolve(_pair, Conflict(), resolution);

        Assert.Equal(expected, action!.Type);
        Assert.Equal("a.txt", action.RelativePath);
    }

    [Fact]
    public void KeepLeft_WhenLeftDeletedTheFile_PropagatesTheDeletion()
    {
        // "Keep left" means the left side's state wins, and a deletion is a state.
        Write("right", "a.txt");

        var action = ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepLeft);

        Assert.Equal(ActionType.DeleteOnRight, action!.Type);
    }

    [Fact]
    public void KeepRight_WhenRightDeletedTheFile_PropagatesTheDeletion()
    {
        Write("left", "a.txt");

        var action = ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepRight);

        Assert.Equal(ActionType.DeleteOnLeft, action!.Type);
    }

    [Theory]
    [InlineData(true, ActionType.CopyLeftToRight)]
    [InlineData(false, ActionType.CopyRightToLeft)]
    public void KeepNewer_CopiesWhicheverWasWrittenLast(bool leftIsNewer, ActionType expected)
    {
        WriteBoth();
        var older = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "left", "a.txt"), leftIsNewer ? older.AddDays(1) : older);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "right", "a.txt"), leftIsNewer ? older : older.AddDays(1));

        var action = ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepNewer);

        Assert.Equal(expected, action!.Type);
    }

    [Fact]
    public void KeepNewer_AgainstADeletion_StaysAConflict()
    {
        // A deletion carries no timestamp, so there is nothing to call newer.
        Write("left", "a.txt");

        Assert.Null(ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepNewer));
    }

    [Fact]
    public void KeepNewer_WithIdenticalTimestamps_StaysAConflict()
    {
        WriteBoth();
        var sameMoment = new DateTime(2021, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "left", "a.txt"), sameMoment);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "right", "a.txt"), sameMoment);

        Assert.Null(ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepNewer));
    }

    [Fact]
    public void WhenBothSidesAreGone_ThereIsNothingToResolve()
    {
        Assert.Null(ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepLeft));
        Assert.Null(ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepNewer));
    }

    [Fact]
    public void Resolve_RefusesAnythingThatIsNotAConflict()
    {
        var copy = new SyncAction
        {
            Type = ActionType.CopyLeftToRight, RelativePath = "a.txt", Reason = "new on left"
        };

        Assert.Throws<ArgumentException>(
            () => ConflictResolver.Resolve(_pair, copy, ConflictResolution.KeepLeft));
    }

    [Fact]
    public void ResolveAll_SettlesConflictsAndLeavesEverythingElseAlone()
    {
        WriteBoth();
        var plan = new List<SyncAction>
        {
            new() { Type = ActionType.CopyLeftToRight, RelativePath = "untouched.txt", Reason = "new on left" },
            Conflict(),
            new() { Type = ActionType.DeleteOnLeft, RelativePath = "gone.txt", Reason = "deleted on right" }
        };

        var resolved = ConflictResolver.ResolveAll(_pair, plan, ConflictResolution.KeepLeft);

        Assert.Equal(3, resolved.Count);
        Assert.Equal(ActionType.CopyLeftToRight, resolved[0].Type);
        Assert.Equal("untouched.txt", resolved[0].RelativePath);
        Assert.Equal(ActionType.CopyLeftToRight, resolved[1].Type);
        Assert.Equal("a.txt", resolved[1].RelativePath);
        Assert.Equal(ActionType.DeleteOnLeft, resolved[2].Type);
    }

    [Fact]
    public void ResolveAll_KeepsConflictsItCannotSettle()
    {
        // Unsettleable must stay visible as a conflict, never silently dropped from the plan.
        Write("left", "a.txt");

        var resolved = ConflictResolver.ResolveAll(_pair, [Conflict()], ConflictResolution.KeepNewer);

        Assert.Equal(ActionType.Conflict, Assert.Single(resolved).Type);
    }

    [Fact]
    public void ResolvedActions_SayWhyInTheirReason()
    {
        WriteBoth();

        var action = ConflictResolver.Resolve(_pair, Conflict(), ConflictResolution.KeepLeft);

        Assert.Contains("conflict", action!.Reason);
        // The original reason survives, so the preview still shows what the conflict was.
        Assert.Contains("modified on both sides", action.Reason);
    }

    private static SyncAction Conflict() =>
        new() { Type = ActionType.Conflict, RelativePath = "a.txt", Reason = "modified on both sides" };

    private void WriteBoth()
    {
        Write("left", "a.txt");
        Write("right", "a.txt");
    }

    private void Write(string side, string name) =>
        File.WriteAllText(Path.Combine(_root, side, name), $"{side} contents");
}
