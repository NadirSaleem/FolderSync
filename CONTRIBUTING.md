# Contributing to FolderSync

Project layout, and the reasoning behind decisions that look arbitrary from the
outside. For what the app does and how to use it, see [README.md](README.md).

## Project layout

```
FolderSync.sln
SyncEngine/           <- UI-agnostic core library
  SyncMode.cs          Echo / Sync / Contribute
  FolderPair.cs         a configured pair of folders + mode + excludes
  FileState.cs           one file's size/timestamp/hash
  Scanner.cs               walks a folder into a FileState map
  StateStore.cs             JSON snapshot of last-known state, per pair
  RunSummary.cs              what that pair's last run did, kept beside it
  SyncAction.cs               one planned change (copy/delete/conflict)
  DiffEngine.cs                 current state + last snapshot -> plan
  ActionExecutor.cs               applies a plan to disk
  AppPaths.cs                       every %LocalAppData%\FolderSync path, derived
                                     here and nowhere else, so the CLI and GUI see
                                     the same pairs, settings and snapshots
SyncEngine.Cli/        <- console front-end, also callable from Task Scheduler
  Program.cs
SyncEngine.ViewModels/ <- the view models, deliberately free of WinUI so they can be tested
  MainViewModel.cs       owns the pairs collection, persistence, preview/run
  FolderPairViewModel.cs  editable wrapper around a FolderPair
  ActionRow.cs             display wrapper around a SyncAction (+ how a conflict is settled)
  IUiDispatcher.cs          the one thing these need from the UI: a route back to its thread
  ObservableObject.cs        INotifyPropertyChanged plumbing
  RelayCommand.cs             ICommand over an async method
SyncEngine.Tests/      <- xUnit tests for the engine and the view models
SyncEngine.Gui/        <- WinUI 3 desktop app (builds as FolderSync.exe)
  App.xaml(.cs)           application entry point/startup
  MainWindow.xaml(.cs)    bare Window; hosts MainView as its Content in code-behind
  MainView.xaml(.cs)       the actual UI (pairs list, detail form, preview/run, action list)
  DispatcherQueueUiDispatcher.cs  IUiDispatcher over WinUI's DispatcherQueue
  BoolToVisibilityConverter.cs    true -> Visible, so a view model can expose a bool
  NullToCollapsedConverter.cs     null -> Collapsed
  SyncModeDescriptionConverter.cs SyncMode -> description text
  AppTheme.cs                      the colour themes; add one here and the rest follows
  ThemeController.cs                applies a theme and remembers it in settings.json
  Assets/                            app icon (also used by FsyncInstaller)
```

`SyncEngine.Tests` holds 18 test files, one per concern and named for what they
cover, plus `TestData.cs` — terse builders for `FileState`, snapshots and pairs.
`DiffEngineTests` is pure and in-memory and runs in milliseconds;
`ScannerFilesDifferTests`, `LongPathTests`, `ActionExecutorTests` and the
`StateStore*` tests work against real files in temp directories.

## Why the view models live outside the GUI project

Almost nothing in them is about the UI, but they used to sit in `SyncEngine.Gui`,
where a `net10.0` test project cannot reach them — so `MainViewModel`, `ActionRow`
and `FolderPairViewModel` went untested while carrying the conflict-resolution logic
and the pairs-file persistence.

The coupling turned out to be two lines: a `Visibility` property and
`DispatcherQueue.GetForCurrentThread()`. Both are now interfaces or bools,
implemented in the GUI project. The GUI supplies `IUiDispatcher` over
`DispatcherQueue`; tests use `ImmediateUiDispatcher`, which just runs the callback.

**Keep `SyncEngine.ViewModels` free of `Microsoft.UI.*` and `Windows.*`.** When a
view model needs something from the UI, add an interface there and implement it in
`SyncEngine.Gui`.

## Why `MainView` is a `UserControl`, not a `Window`

`Window` doesn't derive from `FrameworkElement`, so it can't host `x:Bind` or a
`Resources` dictionary the way a `Page` or `UserControl` can. `MainWindow` is
therefore a bare shell that sets `MainView` as its `Content` in code-behind, and all
the actual UI lives in the `UserControl`.

## Why nothing sweeps orphaned snapshots

A pair missing from `pairs.json` is not proof it was deleted. A hand-edited or
half-written `pairs.json`, or a profile restored without it, all look identical to a
deletion — and losing a snapshot makes the next run a first run, which cannot tell a
deletion from a file that never existed. In Echo mode that means a file deleted on
one side gets copied back from the other instead of being removed.

So snapshots are only ever removed off an explicit **Remove** in the GUI
(`StateStore.Delete`), never by inference. The last-run record goes with the snapshot
for a related reason: left behind, it would be picked up by the next pair created
under the same name and shown as that pair's own run.

## Why config paths are derived in one place

`AppPaths` owns every path under `%LocalAppData%\FolderSync`. `StateStore` used to
work its own directory out from `LocalApplicationData` the same way, which meant the
location was written down twice — pointing the app at a different profile moved
`pairs.json` and `settings.json` but left the snapshots behind in the real one.

`AppPathsTests` pins the resolved path to the literal one released versions use,
spelled out rather than read back from `AppPaths`, which would assert nothing. If
that test ever fails, installed pairs stop finding their snapshots and get treated as
first runs. Don't "simplify" it into reusing `AppPaths`.

## Why the last run is its own file

`<pair>.lastrun.json` sits beside the snapshot rather than inside it. A snapshot runs
to megabytes, and appending a few counts shouldn't rewrite all of it, nor should
reading them back deserialize every file entry.

It records failures only, capped, since a run copying a hundred thousand files
shouldn't write a hundred thousand lines. `StateStore.Rename` moves it and `Delete`
removes it. It fails **soft** where a corrupt snapshot throws — the asymmetry is
deliberate: losing a snapshot costs correctness, losing this costs one line of text,
so an unreadable history file must never stop a pair syncing.

Only the last run is kept, by choice rather than as a gap. A list of past runs is a
larger feature and buys little while runs are started by hand with someone watching;
if scheduled runs ever land, that is when it earns its keep.

## Why `Package.wxs` schedules the major upgrade late

`MajorUpgrade Schedule="afterInstallExecute"` is load-bearing. Before it, WiX removed
the old product *before* laying down the new files, while Windows Installer had
already decided — at costing time, with the old payload still on disk — to skip any
file whose version matched. Upgrading Windows App SDK 1.6 to 2.7.2 hit exactly that:
`Microsoft.WinUI.dll` is 3.0.0.0 in both, so it was deleted and never replaced, and
the app wouldn't start from an installer that reported success.

The same rule is why `<Version>` must be bumped per release: two builds of one
version cannot be swapped in place, and `REINSTALL=ALL REINSTALLMODE=vamus` does not
override it.

## Tests

```powershell
dotnet test
```

CI builds the whole solution on `windows-latest` with `-warnaserror`. Building there
matters for `SyncEngine.Gui` even though its logic is tested via
`SyncEngine.ViewModels`: the XAML, the converters and the template wiring are only
checked by compiling, and that needs Windows.

**The CI job asserts how many tests ran**, not just that they passed. A handful adapt
to the machine rather than failing on it — `LongPathTests` need the OS-wide
`LongPathsEnabled`, two `ScanPairTests` need an unused drive letter, and the
unreadable-folder test denies itself read access — so a suite that quietly shrank
would otherwise look exactly like a healthy one. Update the expected count when you
add tests.

`DiffEngineTests` covers all three modes against the scenarios that matter most: new,
modified, deleted and unchanged files on one side; files deleted on both sides since
the last run (a no-op); both delete-vs-modify combinations, which are always a
conflict since there's no file left to hash and a delete and an edit are genuinely
different intents; and the hash-comparer wiring itself — cases where the quick
size/timestamp check and the hash disagree, confirming the hash wins, plus a check
that the comparer is never invoked unless both sides actually changed, since it does
real disk I/O in production.

It stays pure and in-memory throughout, with the comparer as a fake delegate rather
than real hashing, which is what keeps it in milliseconds.
`ScannerFilesDifferTests` separately exercises the real `Scanner.FilesDiffer` against
temp files on disk, including the case `QuickEquals` can't catch: identical size and
timestamp with genuinely different content.

`ActionExecutor` is the only code that writes to the user's files, so
`ActionExecutorTests` goes at both copy directions, both delete directions,
conflicts, path handling, overwriting and every failure path. A transposed argument
there deletes the wrong folder.
