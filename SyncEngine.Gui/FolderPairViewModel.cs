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

    public FolderPairViewModel(FolderPair pair)
    {
        _name = pair.Name;
        SavedName = pair.Name;
        _leftPath = pair.LeftPath;
        _rightPath = pair.RightPath;
        _mode = pair.Mode;
        _excludePatterns = new List<string>(pair.ExcludePatterns);
        _recursive = pair.Recursive;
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
        set => SetField(ref _name, value);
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
        set => SetField(ref _leftPath, value);
    }

    public string RightPath
    {
        get => _rightPath;
        set => SetField(ref _rightPath, value);
    }

    public SyncMode Mode
    {
        get => _mode;
        set => SetField(ref _mode, value);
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
        }
    }

    /// <summary>Whether subfolders are scanned. False means the top folder only.</summary>
    public bool Recursive
    {
        get => _recursive;
        set => SetField(ref _recursive, value);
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
