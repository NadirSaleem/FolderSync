using FolderSync.Engine;

namespace FolderSync.Gui;

/// <summary>
/// Editable, bindable wrapper around a FolderPair. Converts back to the immutable
/// engine type via ToFolderPair() whenever the engine needs one.
/// </summary>
public sealed class FolderPairViewModel : ObservableObject
{
    private string _name;
    private string _leftPath;
    private string _rightPath;
    private SyncMode _mode;
    private bool _isSelected;
    private DateTime? _lastRunUtc;
    private readonly List<string> _excludePatterns;
    private bool _recursive;

    // What this pair looked like when pairs.json was last written. Deliberately separate from
    // SavedName, which is the *state-file* key and is allowed to differ from Name after a
    // rename clash — using it here would leave such a pair looking permanently unsaved.
    private string _cleanName;
    private string _cleanLeftPath;
    private string _cleanRightPath;
    private SyncMode _cleanMode;
    private bool _cleanRecursive;
    private string[] _cleanExcludePatterns;

    public FolderPairViewModel(FolderPair pair)
    {
        _name = pair.Name;
        SavedName = pair.Name;
        _leftPath = pair.LeftPath;
        _rightPath = pair.RightPath;
        _mode = pair.Mode;
        _excludePatterns = new List<string>(pair.ExcludePatterns);
        _recursive = pair.Recursive;

        // Loaded from pairs.json, so it starts clean.
        _cleanName = _name;
        _cleanLeftPath = _leftPath;
        _cleanRightPath = _rightPath;
        _cleanMode = _mode;
        _cleanRecursive = _recursive;
        _cleanExcludePatterns = _excludePatterns.ToArray();
    }

    /// <summary>
    /// Whether this pair has edits that are not in pairs.json yet. Drives whether Save is
    /// offered at all: without it the button is always enabled and there is no way to tell,
    /// from looking at the window, that anything is pending.
    /// </summary>
    public bool IsDirty =>
        !string.Equals(_name, _cleanName, StringComparison.Ordinal) ||
        !string.Equals(_leftPath, _cleanLeftPath, StringComparison.Ordinal) ||
        !string.Equals(_rightPath, _cleanRightPath, StringComparison.Ordinal) ||
        _mode != _cleanMode ||
        _recursive != _cleanRecursive ||
        !_excludePatterns.SequenceEqual(_cleanExcludePatterns, StringComparer.Ordinal);

    /// <summary>
    /// Records the current values as the saved ones, so <see cref="IsDirty"/> goes false.
    /// Called once pairs.json has actually been written — never before, because a failed
    /// write would otherwise leave edits looking saved when they are not.
    /// </summary>
    public void MarkSaved()
    {
        _cleanName = _name;
        _cleanLeftPath = _leftPath;
        _cleanRightPath = _rightPath;
        _cleanMode = _mode;
        _cleanRecursive = _recursive;
        _cleanExcludePatterns = _excludePatterns.ToArray();
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>
    /// SetField, plus the IsDirty notification every editable field owes. Editing a pair
    /// changes whether it needs saving, and the Save button can only grey itself out if it
    /// hears about it.
    /// </summary>
    private bool SetEditableField<T>(ref T field, T value, string propertyName)
    {
        if (!SetField(ref field, value, propertyName))
            return false;

        OnPropertyChanged(nameof(IsDirty));
        return true;
    }

    /// <summary>Checked in the pairs list to include this pair in a batch Preview/Run.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string Name
    {
        get => _name;
        set => SetEditableField(ref _name, value, nameof(Name));
    }

    /// <summary>
    /// The name as last written to pairs.json. Sync state is keyed by this, not Name, so
    /// an unsaved rename in the edit box doesn't split the pair's history across two
    /// state files; SavePairs moves the state over when the rename is saved.
    /// </summary>
    public string SavedName { get; set; }

    public string LeftPath
    {
        get => _leftPath;
        set
        {
            if (SetEditableField(ref _leftPath, value, nameof(LeftPath)))
                OnPropertyChanged(nameof(Summary));
        }
    }

    public string RightPath
    {
        get => _rightPath;
        set
        {
            if (SetEditableField(ref _rightPath, value, nameof(RightPath)))
                OnPropertyChanged(nameof(Summary));
        }
    }

    public SyncMode Mode
    {
        get => _mode;
        set => SetEditableField(ref _mode, value, nameof(Mode));
    }

    /// <summary>When this pair was last run (GUI or CLI); null if never.</summary>
    public DateTime? LastRunUtc
    {
        get => _lastRunUtc;
        set
        {
            if (SetField(ref _lastRunUtc, value))
                OnPropertyChanged(nameof(LastRunText));
        }
    }

    public string LastRunText => _lastRunUtc is { } utc
        ? $"Last run: {utc.ToLocalTime():ddd d MMM yyyy, HH:mm} ({FormatAgo(DateTime.UtcNow - utc)})"
        : "Last run: never";

    private static string FormatAgo(TimeSpan span) => span switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } => $"{(int)span.TotalMinutes} min ago",
        { TotalDays: < 1 } => $"{(int)span.TotalHours} hr ago",
        { TotalDays: < 2 } => "yesterday",
        _ => $"{(int)span.TotalDays} days ago"
    };

    /// <summary>Short one-line summary shown in the pairs list.</summary>
    public string Summary => $"{LeftPath}  →  {RightPath}";

    /// <summary>
    /// Exclude patterns, as carried through from pairs.json. Everything this wrapper fails to
    /// carry is erased on the next save, since SavePairs rewrites *every* pair through
    /// <see cref="ToFolderPair"/>.
    /// </summary>
    public IReadOnlyList<string> ExcludePatterns => _excludePatterns;

    /// <summary>
    /// The patterns as the edit box shows them: one per line, which is how people think about
    /// a list of them. Blank lines are dropped rather than stored, so a trailing newline left
    /// behind while typing doesn't become an empty pattern in pairs.json.
    /// </summary>
    public string ExcludePatternsText
    {
        get => string.Join(Environment.NewLine, _excludePatterns);
        set
        {
            var parsed = ParsePatterns(value);
            if (_excludePatterns.SequenceEqual(parsed, StringComparer.Ordinal))
                return;

            _excludePatterns.Clear();
            _excludePatterns.AddRange(parsed);
            OnPropertyChanged(nameof(ExcludePatternsText));
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    /// <summary>Whether subfolders are scanned. False means the top folder only.</summary>
    public bool Recursive
    {
        get => _recursive;
        set => SetEditableField(ref _recursive, value, nameof(Recursive));
    }

    private static List<string> ParsePatterns(string? text) =>
        (text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    public FolderPair ToFolderPair() => new()
    {
        Name = Name,
        LeftPath = LeftPath,
        RightPath = RightPath,
        Mode = Mode,
        ExcludePatterns = new List<string>(_excludePatterns),
        Recursive = _recursive
    };
}
