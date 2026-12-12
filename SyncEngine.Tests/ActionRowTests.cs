using FolderSync.Engine;
using FolderSync.Gui;
using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// The first tests this type has ever had. <c>ActionRow</c> is the row behind the preview
/// list, and it carries the conflict-resolution logic that shipped in 1.1.0.0 — until now
/// only ever checked by clicking through the GUI, because the view models lived in a WinUI
/// project a test project could not reference. They are in <c>SyncEngine.ViewModels</c> now.
///
/// What matters here is that a row reads as *what will happen*: once a conflict is settled it
/// should stop describing itself as a conflict, and it has to say so through PropertyChanged
/// or the list will go on showing the old answer.
/// </summary>
public class ActionRowTests : IDisposable
{
    private readonly string _root;
    private readonly string _left;
    private readonly string _right;

    public ActionRowTests()
    {
        _root = Directory.CreateTempSubdirectory("fs-row-").FullName;
        _left = Path.Combine(_root, "L");
        _right = Path.Combine(_root, "R");
        Directory.CreateDirectory(_left);
        Directory.CreateDirectory(_right);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void AnOrdinaryAction_OffersNoChoice_AndReportsItself()
    {
        var row = Row(ActionType.CopyLeftToRight, "new on left");

        Assert.False(row.IsConflict);
        Assert.False(row.ShowResolution);
        Assert.False(row.IsUnsettled);
        Assert.Equal(ActionType.CopyLeftToRight, row.Type);
        Assert.Equal("new on left", row.Reason);
    }

    [Fact]
    public void AConflict_StartsUnsettled_AndOffersAChoice()
    {
        var row = Conflict();

        Assert.True(row.IsConflict);
        Assert.True(row.ShowResolution);
        Assert.True(row.IsUnsettled);
        Assert.Equal(ActionType.Conflict, row.Type);
        Assert.Equal(ConflictResolution.Ask, (ConflictResolution)row.ResolutionIndex);
    }

    [Theory]
    [InlineData(ConflictResolution.KeepLeft, ActionType.CopyLeftToRight)]
    [InlineData(ConflictResolution.KeepRight, ActionType.CopyRightToLeft)]
    public void SettlingAConflict_MakesTheRowReadAsWhatWillHappen(
        ConflictResolution choice, ActionType expected)
    {
        var row = Conflict();

        row.ResolutionIndex = (int)choice;

        Assert.Equal(expected, row.Type);
        Assert.False(row.IsUnsettled);
        // Still a conflict by origin — that is what keeps the picker on screen.
        Assert.True(row.IsConflict);
        Assert.True(row.ShowResolution);
        Assert.Equal(expected, row.Effective.Type);
    }

    [Fact]
    public void SettlingAConflict_TellsTheBindingsWhatChanged()
    {
        var row = Conflict();
        var changed = new List<string>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        row.ResolutionIndex = (int)ConflictResolution.KeepLeft;

        // Without these the list would keep showing "Conflict" after the user chose.
        Assert.Contains(nameof(ActionRow.Type), changed);
        Assert.Contains(nameof(ActionRow.Reason), changed);
        Assert.Contains(nameof(ActionRow.TypeLabel), changed);
        Assert.Contains(nameof(ActionRow.IsUnsettled), changed);
    }

    [Fact]
    public void GoingBackToAsk_RestoresTheUnsettledConflict()
    {
        var row = Conflict();
        row.ResolutionIndex = (int)ConflictResolution.KeepLeft;

        row.ResolutionIndex = (int)ConflictResolution.Ask;

        Assert.Equal(ActionType.Conflict, row.Type);
        Assert.True(row.IsUnsettled);
    }

    [Fact]
    public void KeepNewer_ThatCannotBeDecided_LeavesTheConflictStanding()
    {
        var row = Conflict();   // writes a file on each side

        // Identical timestamps: "newer" has no answer, so the row must not pretend otherwise.
        var stamp = new DateTime(2026, 5, 5, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(_left, "both.txt"), stamp);
        File.SetLastWriteTimeUtc(Path.Combine(_right, "both.txt"), stamp);

        row.ResolutionIndex = (int)ConflictResolution.KeepNewer;

        Assert.Equal(ActionType.Conflict, row.Type);
        Assert.True(row.IsUnsettled);
    }

    /// <summary>
    /// The combo box binds by position, so these must line up with ConflictResolution's
    /// declaration order or choosing "Keep source" would silently apply something else.
    /// </summary>
    [Theory]
    [InlineData(0, ConflictResolution.Ask)]
    [InlineData(1, ConflictResolution.KeepLeft)]
    [InlineData(2, ConflictResolution.KeepRight)]
    [InlineData(3, ConflictResolution.KeepNewer)]
    public void ResolutionIndex_MatchesTheEnumOrder(int index, ConflictResolution expected)
    {
        Assert.Equal(expected, (ConflictResolution)index);

        var row = Conflict();
        row.ResolutionIndex = index;
        Assert.Equal(index, row.ResolutionIndex);
    }

    [Fact]
    public void TypeLabel_IsReadableRatherThanTheEnumName()
    {
        var row = Row(ActionType.CopyLeftToRight, "new on left");

        Assert.NotEqual(nameof(ActionType.CopyLeftToRight), row.TypeLabel);
        Assert.False(string.IsNullOrWhiteSpace(row.TypeLabel));
    }

    // ---- helpers ------------------------------------------------------------------------

    private FolderPair Pair() => new()
    {
        Name = "rows",
        LeftPath = _left,
        RightPath = _right,
        Mode = SyncMode.Sync
    };

    private ActionRow Row(ActionType type, string reason) =>
        new(new SyncAction { Type = type, RelativePath = "both.txt", Reason = reason }, Pair());

    /// <summary>
    /// A conflict row with a real file on each side, since resolving one consults the disk to
    /// see which sides still exist.
    /// </summary>
    private ActionRow Conflict()
    {
        File.WriteAllText(Path.Combine(_left, "both.txt"), "left version");
        File.WriteAllText(Path.Combine(_right, "both.txt"), "right version");
        return Row(ActionType.Conflict, "modified on both sides");
    }

    /// <summary>
    /// The plan list sizes its action column by drawing <c>WidestTypeLabel</c> invisibly on
    /// every row, so a label longer than it would be clipped. The property is derived from the
    /// enum and cannot drift on its own — but it would stop bounding anything the moment
    /// TypeLabel started varying with something other than the action type, which is exactly
    /// the change that would look harmless.
    /// </summary>
    [Fact]
    public void WidestTypeLabel_IsAtLeastAsLongAsEveryLabelARowCanShow()
    {
        foreach (var type in Enum.GetValues<ActionType>())
        {
            var label = Row(type, "because").TypeLabel;

            Assert.True(
                label.Length <= ActionRow.WidestTypeLabel.Length,
                $"'{label}' ({label.Length}) is longer than WidestTypeLabel "
                + $"'{ActionRow.WidestTypeLabel}' ({ActionRow.WidestTypeLabel.Length}), "
                + "so the plan list's action column would clip it.");
        }
    }
}
