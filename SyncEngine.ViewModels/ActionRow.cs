using System.ComponentModel;
using FolderSync.Engine;

namespace FolderSync.Gui;

/// <summary>
/// Display wrapper around a SyncAction for the preview ListView. A conflict row also carries
/// how the user wants it settled, and reports itself as the action that settling produces —
/// so once a choice is made the row reads as what will happen, not as an unanswered question.
/// </summary>
public sealed class ActionRow : INotifyPropertyChanged
{
    private readonly SyncAction _planned;
    private readonly FolderPair _pair;
    private SyncAction _effective;
    private ConflictResolution _resolution = ConflictResolution.Ask;

    public ActionRow(SyncAction action, FolderPair pair)
    {
        _planned = action;
        _pair = pair;
        _effective = action;
        PairName = pair.Name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string PairName { get; }
    public string Path => _planned.RelativePath;
    public ActionType Type => _effective.Type;

    /// <summary>
    /// Why the last run could not apply this file, or null if it was not tried or did not
    /// fail. A run is followed by a rescan, and a file that failed to copy still differs, so
    /// it comes straight back into the list as an ordinary pending row — identical to one
    /// never attempted. This is what tells the two apart.
    /// </summary>
    public string? LastError { get; init; }

    /// <summary>
    /// The scan's reason this file is listed, or last run's failure where there was one.
    /// The failure wins: the scan reason is still true, but "new on left" is not the thing
    /// worth reading on a row that was just refused by the disk.
    /// </summary>
    public string Reason => LastError is null
        ? _effective.Reason
        : $"Last run failed — {LastError}";

    /// <summary>Drives the row's warning treatment. See <see cref="LastError"/>.</summary>
    public bool Failed => LastError is not null;

    /// <summary>
    /// The row's tooltip, or null on a row that did not fail — a null tooltip is no tooltip,
    /// so ordinary rows get none rather than one repeating text already fully visible.
    ///
    /// The Reason column trims to fit, and a disk error runs long: "The process cannot access
    /// the file '…' because it is being used by another process" is cut well before its end,
    /// which is the half naming what actually went wrong. Nothing else in the window shows it.
    ///
    /// Safe to bind OneTime: this changes only with <see cref="LastError"/>, which is set once
    /// when the row is built. Settling a conflict cannot alter it — a conflict is never
    /// applied, so a conflict row has no failure to report.
    /// </summary>
    public string? ReasonTooltip => LastError is null ? null : Reason;

    /// <summary>What the diff engine produced, regardless of how it has since been settled.</summary>
    public bool IsConflict => _planned.Type == ActionType.Conflict;

    /// <summary>
    /// Whether to offer the resolution picker on this row. A bool rather than a
    /// <c>Visibility</c>: that enum is WinUI's, and keeping it out of here is what lets these
    /// view models be tested. The XAML converts it via <c>BoolToVisibilityConverter</c>.
    /// </summary>
    public bool ShowResolution => IsConflict;

    /// <summary>
    /// Bound to the row's combo box by position, so the order here is the order of
    /// <see cref="ConflictResolution"/>: Ask, KeepLeft, KeepRight, KeepNewer.
    /// </summary>
    public int ResolutionIndex
    {
        get => (int)_resolution;
        set
        {
            var chosen = (ConflictResolution)value;
            if (!IsConflict || _resolution == chosen)
                return;

            _resolution = chosen;
            // Resolve once, here, rather than from the property getters: those are called
            // repeatedly while binding, and resolving reads the disk.
            _effective = ConflictResolver.Resolve(_pair, _planned, chosen) ?? _planned;

            Notify(nameof(ResolutionIndex));
            Notify(nameof(Type));
            Notify(nameof(Reason));
            Notify(nameof(TypeLabel));
            Notify(nameof(IsUnsettled));
        }
    }

    /// <summary>
    /// True while this row would still be skipped — either untouched, or settled in a way
    /// that can't decide (keeping the newer of an edit and a deletion, say).
    /// </summary>
    public bool IsUnsettled => _effective.Type == ActionType.Conflict;

    /// <summary>The action this row will contribute to the run.</summary>
    public SyncAction Effective => _effective;

    /// <summary>Short glyph-friendly label for the action column.</summary>
    public string TypeLabel => LabelFor(Type);

    private static string LabelFor(ActionType type) => type switch
    {
        ActionType.CopyLeftToRight => "→ Copy to destination",
        ActionType.CopyRightToLeft => "← Copy to source",
        ActionType.DeleteOnRight => "✕ Delete in destination",
        ActionType.DeleteOnLeft => "✕ Delete in source",
        ActionType.Conflict => "⚠ Conflict",
        _ => type.ToString()
    };

    /// <summary>
    /// The longest label <see cref="TypeLabel"/> can return. The plan list draws this invisibly
    /// in its action column on every row, which is what makes that column wide enough for any
    /// label and the same width on every row.
    ///
    /// Derived from the enum rather than written down, so an action type added later is
    /// accounted for instead of being silently cut off.
    /// </summary>
    public static string WidestTypeLabel { get; } =
        Enum.GetValues<ActionType>().Select(LabelFor).MaxBy(label => label.Length)!;

    private void Notify(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
