using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using FolderSync.Engine;

namespace FolderSync.Gui;

public sealed class MainViewModel : ObservableObject
{
    // Shared with the CLI: both read/write the same pairs.json and state snapshots,
    // so a pair added in one tool shows up in the other.
    private readonly string _pairsFilePath;
    private readonly StateStore _stateStore;

    // Lets background scan callbacks post status updates back to the UI thread without
    // touching StatusText off-thread. Injected rather than DispatcherQueue.GetForCurrentThread():
    // that can only be obtained from a running WinUI app's UI thread, which made this class
    // impossible to construct in a test.
    private readonly IUiDispatcher _dispatcher;

    // Keyed by pair view-model instance (identity is stable even if Name is edited) so
    // Run can re-apply exactly what Preview last computed for each checked pair.
    // Rows rather than raw actions: a conflict row carries how the user chose to settle
    // it, so the rows are what the run has to be built from.
    private readonly Dictionary<FolderPairViewModel, List<ActionRow>> _lastPlans = new();

    // Non-null while a Preview or Run is in progress; Cancel signals it.
    private CancellationTokenSource? _operationCts;

    private FolderPairViewModel? _selectedPair;
    private string _statusText = "Check one or more pairs, then Preview to see what would change.";

    /// <summary>
    /// Everything that reaches outside this class is a parameter, so a test can point it at a
    /// temporary folder instead of the user's real <c>pairs.json</c> and snapshots. The GUI
    /// passes the WinUI dispatcher and the shared paths; see the overload below.
    /// </summary>
    /// <param name="dispatcher">Route back to the UI thread. Tests pass <see cref="ImmediateUiDispatcher"/>.</param>
    /// <param name="pairsFilePath">The pairs file to read and write. Shared with the CLI in the real app.</param>
    /// <param name="stateStore">Where per-pair snapshots live.</param>
    public MainViewModel(IUiDispatcher dispatcher, string pairsFilePath, StateStore stateStore)
    {
        _dispatcher = dispatcher;
        _pairsFilePath = pairsFilePath;
        _stateStore = stateStore;
        Pairs = new ObservableCollection<FolderPairViewModel>(LoadPairs().Select(p => new FolderPairViewModel(p)));
        foreach (var pair in Pairs)
            pair.PropertyChanged += OnPairPropertyChanged;
        Pairs.CollectionChanged += OnPairsCollectionChanged;

        PreviewCommand = new RelayCommand(
            // Lambda, not a method group: PreviewAsync has an optional second parameter for
            // the failures a re-preview carries, and a method group will not convert.
            () => RunCancellableAsync(token => PreviewAsync(token)),
            () => _operationCts is null && Pairs.Any(p => p.IsSelected));
        RunCommand = new RelayCommand(
            () => RunCancellableAsync(RunAsync),
            // Previewed is enough — an empty plan is still worth running, because that is
            // what records the snapshot for a pair that is already in sync.
            () => _operationCts is null && Pairs.Any(p => p.IsSelected && _lastPlans.ContainsKey(p)));
        CancelCommand = new RelayCommand(CancelAsync, () => _operationCts is { IsCancellationRequested: false });
        AddPairCommand = new RelayCommand(AddPairAsync);
        RemovePairCommand = new RelayCommand(RemovePairAsync, () => SelectedPair is not null);
        // Only offered when there is something to save. The button is styled as the accent
        // one, and WinUI greys an accent button out when its command says no — so this is
        // also what makes Save look like Cancel until an edit is actually pending.
        SaveEditsCommand = new RelayCommand(SaveEditsAsync, () => SelectedPair?.IsDirty == true);
    }

    private void OnPairsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (FolderPairViewModel pair in e.OldItems)
            {
                pair.PropertyChanged -= OnPairPropertyChanged;
                _lastPlans.Remove(pair);
            }

        if (e.NewItems is not null)
            foreach (FolderPairViewModel pair in e.NewItems)
                pair.PropertyChanged += OnPairPropertyChanged;

        RaiseCanExecuteChanged();
    }

    private void OnPairPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Typing in the form changes whether Save has anything to do. Nothing else about the
        // window depends on it, so this is deliberately not the full RaiseCanExecuteChanged.
        if (e.PropertyName == nameof(FolderPairViewModel.IsDirty))
        {
            SaveEditsCommand.RaiseCanExecuteChanged();
            return;
        }

        if (e.PropertyName != nameof(FolderPairViewModel.IsSelected))
            return;

        // A stale plan could otherwise be Run against a selection the user just changed.
        Plan.Clear();
        _lastPlans.Clear();

        var checkedCount = Pairs.Count(p => p.IsSelected);
        StatusText = checkedCount == 0
            ? "Check one or more pairs, then Preview to see what would change."
            : $"{checkedCount} pair(s) checked — click Preview to see what would change.";

        RaiseCanExecuteChanged();
    }

    public ObservableCollection<FolderPairViewModel> Pairs { get; }

    public ObservableCollection<ActionRow> Plan { get; } = new();

    /// <summary>The pair currently open in the detail-edit form. Independent of which
    /// pairs are checked for batch Preview/Run.</summary>
    public FolderPairViewModel? SelectedPair
    {
        get => _selectedPair;
        set
        {
            if (!SetField(ref _selectedPair, value))
                return;

            // Re-read on every click so runs done from the CLI since startup show up too.
            if (value is not null)
                RefreshLastRun(value);

            RaiseCanExecuteChanged();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetField(ref _statusText, value);
    }

    public RelayCommand PreviewCommand { get; }
    public RelayCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand AddPairCommand { get; }
    public RelayCommand RemovePairCommand { get; }
    public RelayCommand SaveEditsCommand { get; }

    private async Task AddPairAsync()
    {
        var vm = new FolderPairViewModel(new FolderPair
        {
            Name = $"New pair {Pairs.Count + 1}",
            LeftPath = "",
            RightPath = "",
            Mode = SyncMode.Sync
        });
        Pairs.Add(vm);
        SelectedPair = vm;
        SavePairs();
        await Task.CompletedTask;
    }

    private async Task RemovePairAsync()
    {
        if (SelectedPair is null)
            return;

        // The name the snapshot is filed under, which is not necessarily what's in the
        // textbox: Name carries unsaved edits, SavedName is what StateStore knows.
        var stateKey = SelectedPair.SavedName;

        Pairs.Remove(SelectedPair);
        SelectedPair = null;

        // pairs.json first. If writing it fails, the pair is still configured as far as the
        // next launch is concerned, and throwing away its history would leave it configured
        // but historyless — the next run becomes a first run and can't detect deletions.
        SavePairs();

        // A snapshot reaches tens of megabytes on a large pair, so leaving it behind is how
        // the state folder grows without bound. Only delete it if no pair still claims that
        // name: two pairs can share a SavedName when a rename clashed, and taking the
        // survivor's history with the one being removed would be worse than wasting the disk.
        if (!Pairs.Any(p => string.Equals(p.SavedName, stateKey, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                _stateStore.Delete(stateKey);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The pair is gone either way; this only wastes disk, so say so and move on
                // rather than failing a removal that has already happened.
                StatusText = $"Removed the pair, but couldn't delete its sync history: {ex.Message}";
            }
        }

        await Task.CompletedTask;
    }

    private async Task SaveEditsAsync()
    {
        // Names/paths/mode are edited in place on the view model; just persist.
        var stranded = SavePairs();
        StatusText = stranded.Count == 0
            ? "Saved."
            : $"Saved, but couldn't carry over sync history for {string.Join(", ", stranded)} — "
              + "another pair already has history under that name.";
        await Task.CompletedTask;
    }

    /// <summary>Runs a Preview/Run with a fresh cancellation token that Cancel can signal.</summary>
    private async Task RunCancellableAsync(Func<CancellationToken, Task> operation)
    {
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        RaiseCanExecuteChanged();
        try
        {
            await operation(cts.Token);
        }
        finally
        {
            _operationCts = null;
            RaiseCanExecuteChanged();
        }
    }

    private async Task CancelAsync()
    {
        if (_operationCts is null)
            return;

        _operationCts.Cancel();
        StatusText = "Cancelling — finishing up the current file…";
        RaiseCanExecuteChanged();
        await Task.CompletedTask;
    }

    /// <param name="lastRunErrors">
    /// Per-pair, per-path failures from the run that is re-previewing, so each row that comes
    /// back carries why that file failed. Null for an ordinary Preview.
    /// </param>
    private async Task PreviewAsync(
        CancellationToken cancellationToken,
        IReadOnlyDictionary<FolderPairViewModel, Dictionary<string, string>>? lastRunErrors = null)
    {
        var checkedPairs = Pairs.Where(p => p.IsSelected).ToList();
        if (checkedPairs.Count == 0)
            return;

        StatusText = "Scanning…";
        Plan.Clear();
        _lastPlans.Clear();

        var totalActions = 0;
        var totalConflicts = 0;
        var failures = new List<string>();

        foreach (var pairVm in checkedPairs)
        {
            var pair = pairVm.ToFolderPair();
            ReportStatus(checkedPairs.Count == 1 ? "Scanning…" : $"Scanning '{pair.Name}'…");

            try
            {
                var (plan, conflictCount) = await Task.Run(() => BuildPlan(pair, pairVm.SavedName, cancellationToken));
                Dictionary<string, string>? pairErrors = null;
                lastRunErrors?.TryGetValue(pairVm, out pairErrors);

                var rows = plan.Select(action => new ActionRow(action, pair)
                {
                    LastError = pairErrors is not null
                        && pairErrors.TryGetValue(action.RelativePath, out var failure)
                            ? failure
                            : null
                }).ToList();
                _lastPlans[pairVm] = rows;

                foreach (var row in rows)
                    Plan.Add(row);

                totalActions += plan.Count;
                totalConflicts += conflictCount;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A partial preview would make Run act on only some of the checked pairs.
                Plan.Clear();
                _lastPlans.Clear();
                StatusText = "Preview cancelled.";
                RaiseCanExecuteChanged();
                return;
            }
            catch (Exception ex)
            {
                failures.Add($"'{pair.Name}': {ex.Message}");
            }
        }

        StatusText = BuildScanSummary(checkedPairs.Count, totalActions, totalConflicts, failures);
        RaiseCanExecuteChanged();
    }

    private static string BuildScanSummary(int pairCount, int totalActions, int totalConflicts, List<string> failures)
    {
        var summary = totalActions == 0 && failures.Count == 0
            ? "Already in sync — nothing to do."
            : pairCount == 1
                ? $"{totalActions} change(s) planned."
                : $"{totalActions} change(s) planned across {pairCount} pair(s).";

        if (totalConflicts > 0)
            summary += $" {totalConflicts} conflict(s) — choose how to settle each one in the list.";

        if (failures.Count > 0)
            summary += $" Error scanning {failures.Count}: {string.Join("; ", failures)}";

        return summary;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // Pairs with an empty plan are included deliberately: applying nothing and then
        // saving the snapshot is how an already-in-sync pair gets state at all. Without it
        // the next run can't tell a deletion from a file that was never on that side, and
        // would copy a deleted file back instead of removing it.
        var runnablePairs = Pairs.Where(p => p.IsSelected && _lastPlans.ContainsKey(p)).ToList();
        if (runnablePairs.Count == 0)
            return;

        StatusText = runnablePairs.Count == 1 ? "Applying changes…" : $"Applying changes to {runnablePairs.Count} pair(s)…";

        var totalApplied = 0;
        var totalFailed = 0;
        var totalConflicts = 0;
        var totalPlanned = runnablePairs.Sum(p => _lastPlans[p].Count);
        var cancelled = false;

        // A whole pair that threw: the run never reached individual files, so there is no row
        // to hang the reason on and it has to be said in the status line.
        var pairFailures = new List<string>();

        // Individual files that threw, keyed by pair and then relative path. Handed to the
        // rescan below so each failed file's own row says why it failed.
        var fileErrors = new Dictionary<FolderPairViewModel, Dictionary<string, string>>();

        foreach (var pairVm in runnablePairs)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var pair = pairVm.ToFolderPair();
            // Built now, so each conflict row contributes whatever its chosen
            // resolution settled it as — or stays a conflict for the executor to count.
            var plan = _lastPlans[pairVm].Select(row => row.Effective).ToList();
            var stateKey = pairVm.SavedName;

            try
            {
                var result = await Task.Run(() =>
                {
                    var appliedSoFar = 0;
                    void OnBeforeApply(SyncAction action)
                    {
                        appliedSoFar++;
                        var verb = action.Type switch
                        {
                            ActionType.CopyLeftToRight or ActionType.CopyRightToLeft => "Copying",
                            ActionType.DeleteOnLeft or ActionType.DeleteOnRight => "Deleting",
                            _ => "Applying"
                        };
                        ReportStatus($"{verb} '{action.RelativePath}' ({appliedSoFar:N0}/{plan.Count:N0}) — '{pair.Name}'");
                    }

                    var applyResult = ActionExecutor.Apply(pair, plan, OnBeforeApply, cancellationToken);

                    // Skip the snapshot on cancel: the old one plus the actions that did
                    // finish still diffs correctly (each finished action left both sides
                    // agreeing), whereas a fresh snapshot would bake in the unfinished ones.
                    if (applyResult.Cancelled)
                        return applyResult;

                    var scanned = 0;
                    void OnFileScanned()
                    {
                        scanned++;
                        if (scanned % 25 == 0)
                            ReportStatus($"Applying changes to '{pair.Name}'… rescanning ({scanned:N0} file(s) so far)");
                    }

                    try
                    {
                        var (newLeft, newRight) = Scanner.ScanPair(pair, OnFileScanned, cancellationToken);
                        _stateStore.Save(stateKey, new PairSnapshot
                        {
                            Left = newLeft,
                            Right = newRight,
                            LastRunUtc = DateTime.UtcNow
                        });
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        applyResult.Cancelled = true;
                    }

                    return applyResult;
                });

                _stateStore.SaveRunSummary(stateKey, RunSummary.From(result, DateTime.UtcNow));
                RefreshLastRun(pairVm);
                totalApplied += result.Applied;
                totalFailed += result.Failed;
                totalConflicts += result.Conflicts;

                if (result.Errors.Count > 0)
                {
                    // Indexer rather than ToDictionary: a repeated path would throw, and
                    // crashing at the end of a long run is a poor trade for last-one-wins.
                    var forPair = new Dictionary<string, string>();
                    foreach (var error in result.Errors)
                        forPair[error.RelativePath] = error.Message;
                    fileErrors[pairVm] = forPair;
                }

                if (result.Cancelled)
                {
                    cancelled = true;
                    break;
                }
            }
            catch (Exception ex)
            {
                pairFailures.Add($"'{pair.Name}': {ex.Message}");
            }
        }

        var pairSuffix = pairFailures.Count > 0
            ? $" Couldn't run — {string.Join("; ", pairFailures)}"
            : "";

        if (cancelled)
        {
            // The plan no longer matches what's on disk; don't let Run replay it.
            Plan.Clear();
            _lastPlans.Clear();

            // Cancelling skips the rescan, so no rows come back to carry the failures and
            // this line is the only place left to say them.
            var stoppedSuffix = totalFailed > 0 ? $" {totalFailed} failed — {Describe(fileErrors)}." : "";

            StatusText = $"Cancelled. Applied {totalApplied:N0} of {totalPlanned:N0} change(s) before stopping"
                + " — click Preview to see what's left." + stoppedSuffix + pairSuffix;
            return;
        }

        // Re-preview so the list reflects the post-run state, carrying each failure onto the
        // row for the file it happened to.
        await PreviewAsync(cancellationToken, fileErrors);

        // Written after the rescan, not before. PreviewAsync ends by setting its own summary,
        // so a result written first was overwritten the instant it was set — the run's own
        // outcome never reached the screen at all on this path.
        var failedSuffix = totalFailed == 0
            ? ""
            : Plan.Count > 0
                ? totalFailed == 1
                    ? " The one that failed is listed below, with the reason."
                    : $" The {totalFailed} that failed are listed below, with the reason."
                : $" {totalFailed} failed — {Describe(fileErrors)}.";

        StatusText = $"Done. Applied {totalApplied}, failed {totalFailed}, conflicts {totalConflicts}."
            + failedSuffix + pairSuffix;
    }

    /// <summary>
    /// The per-file failures as one line, for when there is no list to read them in — a
    /// cancelled run clears the plan. Capped, because a run that failed on three hundred
    /// files would otherwise produce a status line nobody can read.
    /// </summary>
    private static string Describe(Dictionary<FolderPairViewModel, Dictionary<string, string>> fileErrors)
    {
        const int MaxShown = 3;

        var lines = fileErrors
            .SelectMany(pair => pair.Value.Select(error => $"{error.Key}: {error.Value}"))
            .ToList();

        var shown = string.Join("; ", lines.Take(MaxShown));
        return lines.Count > MaxShown ? $"{shown}; and {lines.Count - MaxShown} more" : shown;
    }

    private (List<SyncAction> plan, int conflictCount) BuildPlan(FolderPair pair, string stateKey, CancellationToken cancellationToken)
    {
        var scanned = 0;
        void OnFileScanned()
        {
            scanned++;
            if (scanned % 25 == 0)
                ReportStatus($"Scanning… {scanned:N0} file(s) found so far");
        }

        var (currentLeft, currentRight) = Scanner.ScanPair(pair, OnFileScanned, cancellationToken);
        var snapshot = _stateStore.Load(stateKey);

        var plan = DiffEngine.BuildPlan(pair, currentLeft, currentRight, snapshot, relPath =>
        {
            // Hashing can be slow on big files — check between each one.
            cancellationToken.ThrowIfCancellationRequested();
            return ContentsDiffer(pair, relPath);
        });

        var conflictCount = plan.Count(a => a.Type == ActionType.Conflict);
        return (plan, conflictCount);
    }

    private static bool ContentsDiffer(FolderPair pair, string relativePath)
    {
        try
        {
            return Scanner.FilesDiffer(pair.LeftPath, pair.RightPath, relativePath);
        }
        catch
        {
            // Can't prove they're identical — treat as a conflict rather than guess.
            return true;
        }
    }

    private List<FolderPair> LoadPairs()
    {
        if (!File.Exists(_pairsFilePath))
            return new List<FolderPair>();

        var json = File.ReadAllText(_pairsFilePath);
        return JsonSerializer.Deserialize<List<FolderPair>>(json) ?? new List<FolderPair>();
    }

    /// <summary>Writes pairs.json and moves sync state along with any renamed pairs.
    /// Returns the names of renamed pairs whose state couldn't be moved.</summary>
    private List<string> SavePairs()
    {
        var pairs = Pairs.Select(vm => vm.ToFolderPair()).ToList();
        var json = JsonSerializer.Serialize(pairs, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_pairsFilePath, json);

        // Every pair is rewritten on every save, so every pair is now clean. Marked here
        // rather than in SaveEditsAsync so that Add and Remove — which also write the file —
        // cannot leave a pair looking unsaved when it isn't. Strictly after the write: if it
        // throws, the edits really are still unsaved and Save must stay lit.
        foreach (var vm in Pairs)
            vm.MarkSaved();

        var stranded = new List<string>();
        foreach (var vm in Pairs.Where(vm => vm.Name != vm.SavedName))
        {
            // On a clash, leave SavedName alone so the pair keeps using its existing history.
            if (_stateStore.Rename(vm.SavedName, vm.Name))
                vm.SavedName = vm.Name;
            else
                stranded.Add($"'{vm.Name}'");
        }
        return stranded;
    }

    /// <summary>
    /// Fills in when a pair last ran and what that run did.
    /// </summary>
    /// <remarks>
    /// The time comes from the summary when there is one, and only falls back to the
    /// snapshot's timestamp otherwise. Two reasons for that order: a cancelled run writes no
    /// snapshot, so the snapshot's time would still be the run before it; and the fallback is
    /// what keeps the line working for a pair last run before summaries were recorded, which
    /// is every pair the first time this version starts.
    /// </remarks>
    private void RefreshLastRun(FolderPairViewModel pairVm)
    {
        var summary = _stateStore.LoadRunSummary(pairVm.SavedName);

        pairVm.LastRun = summary;
        pairVm.LastRunUtc = summary?.FinishedUtc ?? _stateStore.GetLastRunUtc(pairVm.SavedName);
    }

    /// <summary>Sets StatusText safely whether called from the UI thread or a background scan.</summary>
    private void ReportStatus(string text)
    {
        // Once Cancel is clicked, keep its "Cancelling…" message up rather than letting
        // in-flight progress updates overwrite it.
        void Apply()
        {
            if (_operationCts?.IsCancellationRequested != true)
                StatusText = text;
        }

        if (_dispatcher.HasThreadAccess)
            Apply();
        else
            _dispatcher.Post(Apply);
    }

    private void RaiseCanExecuteChanged()
    {
        PreviewCommand.RaiseCanExecuteChanged();
        RunCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        RemovePairCommand.RaiseCanExecuteChanged();
        SaveEditsCommand.RaiseCanExecuteChanged();
    }
}
