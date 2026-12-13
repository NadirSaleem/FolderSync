# FolderSync

[![CI](https://github.com/NadirSaleem/FolderSync/actions/workflows/ci.yml/badge.svg)](https://github.com/NadirSaleem/FolderSync/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A modern, maintained replacement for SyncToy's folder-pair sync model, built for
Windows 11 on .NET 10 — a core engine, CLI, and WinUI 3 GUI.

## Installing FolderSync on Windows

### Quick install (recommended)

Download the latest `FolderSyncSetup.msi` from the
[Releases page](https://github.com/NadirSaleem/FolderSync/releases/latest),
run it (double-click it, or `msiexec /i FolderSyncSetup.msi`), and step
through the install wizard — accept the license, pick an install directory
(defaults to `%LocalAppData%\Programs\FolderSync`), and it adds Desktop and
Start Menu shortcuts. No admin rights or UAC prompt needed.

### Building the installer from source

Only needed if you want to build the MSI yourself instead of using a release.

**Prerequisites:**

- Windows 11
- .NET 10 SDK
- The Windows App SDK workload — Visual Studio 2022's ".NET Desktop Development"
  and "Windows application development" workloads, or the standalone Windows
  App SDK tooling
- The `wix` global dotnet tool:
  ```powershell
  dotnet tool install --global wix --version 5.0.2
  wix extension add WixToolset.UI.wixext/5.0.2 --global
  ```

**Build:**

```powershell
cd FolderSync\FsyncInstaller
.\build.ps1
```

This publishes a self-contained `SyncEngine.Gui` build — whose output is
`FolderSync.exe`, since the project name and the executable name differ — and
produces `FsyncInstaller\FolderSyncSetup.msi` (gitignored — not checked into the
repo), which you then run the same way as the release download above.

To reinstall after rebuilding, bump `$Version` in `build.ps1` (or pass
`-Version X.Y.Z.W`) above whatever's currently installed — Windows Installer
treats an equal-or-lower version as a downgrade and blocks it. Check what's
currently installed with:

```powershell
$installer = New-Object -ComObject WindowsInstaller.Installer
$installer.RelatedProducts("{A325883B-D61C-43A6-B2DC-CC0D59E32954}") |
    ForEach-Object { $installer.ProductInfo($_, "VersionString") }
```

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
  AppPaths.cs                       shared %LocalAppData%\FolderSync locations
                                     (pairs.json, state snapshots) so CLI and
                                     GUI see the same configured pairs
SyncEngine.Cli/        <- console front-end, also callable from Task Scheduler
  Program.cs
SyncEngine.ViewModels/ <- the view models, deliberately free of WinUI so they can be tested
  MainViewModel.cs       owns the pairs collection, persistence, preview/run
  FolderPairViewModel.cs  editable wrapper around a FolderPair
  ActionRow.cs             display wrapper around a SyncAction (+ how a conflict is settled)
  IUiDispatcher.cs          the one thing these need from the UI: a route back to its thread.
                             The GUI implements it over DispatcherQueue; tests use
                             ImmediateUiDispatcher, which just runs the callback
  ObservableObject.cs        INotifyPropertyChanged plumbing
  RelayCommand.cs             ICommand over an async method
SyncEngine.Tests/      <- xUnit tests for the engine and the view models
  TestData.cs            terse builders for FileState/snapshots/pairs
  DiffEngineTests.cs      Echo / Contribute / Sync coverage
  ScannerExcludeTests.cs   which paths an exclude pattern matches
  ScannerWalkTests.cs       how the tree is walked (pruning, recursion, unreadable folders)
  ScanPairTests.cs           a missing folder is refused, an empty one still deletes
  ScannerFilesDifferTests.cs  real-disk tests for hash-based conflict checks
  LongPathTests.cs             scan/copy/hash past MAX_PATH
  ConflictResolverTests.cs      which side a resolution keeps
  ActionExecutorTests.cs         the only code that changes the user's files: copy and
                                  delete, each direction, and every way they can fail
  CancellationTests.cs            mid-run cancellation leaves finished files alone
  StateStoreSaveTests.cs           a snapshot is swapped in, never written over
  StateStoreLoadTests.cs            a damaged snapshot stops the run rather than lying
  StateStoreRenameTests.cs           a renamed pair keeps its sync history
  StateStoreDeleteTests.cs            a deleted pair takes its history with it
  RunSummaryTests.cs                   what the last run did outlives the window
  AppPathsTests.cs                      only one place decides where the config folder is
  MainViewModelTests.cs                  what Preview lists, when Run is offered
  ActionRowTests.cs                       settling a conflict changes what the row reads as
  FolderPairViewModelTests.cs              editing a pair doesn't silently drop its excludes
SyncEngine.Gui/        <- WinUI 3 desktop app (builds as FolderSync.exe)
  App.xaml(.cs)           application entry point/startup
  MainWindow.xaml(.cs)    bare Window; hosts MainView as its Content in code-behind
  MainView.xaml(.cs)       the actual UI (pairs list, detail form, preview/run, action list) —
                            lives in a UserControl, not directly on Window, because Window
                            doesn't derive from FrameworkElement and can't host x:Bind or
                            a Resources dictionary the way a Page/UserControl can
  DispatcherQueueUiDispatcher.cs IUiDispatcher over WinUI's DispatcherQueue — the WinUI half
                                  of the seam that keeps the view models testable
  BoolToVisibilityConverter.cs   XAML value converter (true -> Visible), so a view model can
                                  expose a bool instead of WinUI's Visibility enum
  NullToCollapsedConverter.cs    XAML value converter (null -> Collapsed)
  SyncModeDescriptionConverter.cs XAML value converter (SyncMode -> description text)
  AppTheme.cs                      the colour themes; add one here and the rest follows
  ThemeController.cs                applies a theme and remembers it in settings.json
  Assets/                            app icon (also used by FsyncInstaller)
```

The view models deliberately live outside this project, in `SyncEngine.ViewModels`. Almost
nothing in them is about the UI, but they used to sit here, where a `net10.0` test project
cannot reach them — so `MainViewModel`, `ActionRow` and `FolderPairViewModel` went untested
while carrying the conflict-resolution logic and the pairs-file persistence. The coupling
turned out to be two lines: a `Visibility` property and `DispatcherQueue.GetForCurrentThread()`.
Both are now interfaces or bools, implemented here. Keep `SyncEngine.ViewModels` free of
`Microsoft.UI.*` and `Windows.*`; when a view model needs something from the UI, add an
interface there and implement it here.

## How the sync decision works

Each run:
1. **Scan** both folders (`Scanner`) — fast size+timestamp comparison, no hashing by default.
2. **Load** the last-known state of both sides from `pairs.json`'s companion snapshot (`StateStore`).
3. **Diff** the two sides (`DiffEngine`). **Sync** compares each side against the
   last-known snapshot, to classify every file as new / modified / deleted / unchanged
   on that side. **Echo** and **Contribute** compare the two sides directly against
   each other and ignore the snapshot.
4. Apply mode rules:
   - **Echo** — left is master, right mirrors it exactly, including deletes.
   - **Contribute** — same as Echo but never deletes on the right.
   - **Sync** — changes propagate whichever direction they happened; a file changed
     on *both* sides since the last run is checked against a SHA-256 hash of both
     copies before being flagged as a **Conflict** — a size/timestamp mismatch
     alone isn't proof the content actually differs, and a match alone isn't proof
     it doesn't.
5. **Preview** shows the plan without touching disk. **Run** applies it, then saves
   a fresh snapshot so next time's diff is accurate.

Step 1 refuses rather than guessing when a folder it needs isn't there. A folder that is
**missing** is not the same as one that is **empty**: an empty side means every file that
was there is gone, which Echo faithfully reproduces by deleting the other side. So a pair
whose source folder failed to mount would otherwise wipe its own backup. Which sides must
be present depends on the mode — Echo and Contribute need the left, since that is what the
plan is derived from, while Sync needs both. A destination that doesn't exist yet is fine
(it gets created), as long as the drive it lives on is reachable. A folder that exists and
is genuinely empty still propagates its deletions, as it should.

A run with nothing to do still saves that snapshot. That is the only way a pair which is
already in sync gets any state at all, and in **Sync** mode it matters: with no snapshot
step 3 has nothing to compare against, so a file you later delete on one side looks like
a file that is *new on the other* — and gets copied back rather than removed. Run an
in-sync Sync pair once and deletions behave correctly from then on.

Echo and Contribute pairs are unaffected either way, because their diff never reads the
snapshot — a file only on the right is a deletion to Echo whether or not state was ever
recorded. They still save one, so it is already there if you switch the pair to Sync.

### Settling conflicts

A conflict is never resolved automatically — the two sides disagree and only you know
which is right. Left alone it is reported and skipped, every run, so a conflict you
ignore stays visible rather than being decided for you.

| Resolution | What it does |
| --- | --- |
| *(none)* | Report and skip. The default. |
| `left` | The left side's state wins. |
| `right` | The right side's state wins. |
| `newer` | Whichever file was written most recently wins. |

Keeping a side means that side's **state** wins, not merely its copy of the file: if
that side deleted the file, the deletion is what gets propagated. That matters for the
second shape a conflict comes in — one side edited the file while the other deleted it.

`newer` cannot settle every conflict. A deletion carries no timestamp, so an edit
against a deletion has nothing to compare; and two files written in the same moment
have no newer side. Both stay conflicts rather than being guessed at, and are still
reported.

In the **GUI**, each conflict row in the plan list has a dropdown. Choosing an option
rewrites that row to show the copy or delete it became, so you can see what Run will do
before running it. Rows are settled one at a time — the choice is per file, not per pair.

In the **CLI**, pass `--resolve left|right|newer` to `preview` or `run`. The same flag
on `preview` shows what it would do without touching anything:

```powershell
sync preview Photos --resolve newer
sync run Photos --resolve newer
```

## Build & run (requires .NET 10 SDK)

```powershell
cd FolderSync
dotnet build

cd SyncEngine.Cli
dotnet run -- add Documents "C:\Users\you\Documents" "D:\Backup\Documents" Sync
dotnet run -- preview Documents
dotnet run -- run Documents
```

### Excluding files and folders

A pair can skip files by pattern, set either at `add` time or afterwards:

```powershell
sync add Code "C:\src" "D:\Backup\src" Echo --exclude "*.tmp" --exclude node_modules
sync exclude Code                        # show what this pair skips
sync exclude Code --add "bin\Debug"
sync exclude Code --remove "*.tmp"
sync exclude Code --clear
```

Patterns use `*` and `?`, match case-insensitively, and are read one of two ways:

| Pattern | Meaning |
| --- | --- |
| `*.tmp`, `Thumbs.db` | That file name, anywhere in the tree |
| `node_modules` | That **folder** and everything in it, at any depth |
| `bin\Debug` | Anchored at the top of the pair — skips `bin\Debug` but not `src\bin\Debug` |

A trailing `\` or `\*` means the same as the bare name, and forward slashes work
interchangeably with backslashes. Quote any pattern containing `*` so the shell
passes it through unchanged.

An excluded folder is skipped rather than walked, so its contents cost nothing
at all to ignore — excluding a `node_modules` of 5,000 files took a scan of that
tree from 89 ms to 1.6 ms in testing. A folder that can't be read still fails the
scan rather than being quietly skipped: a file missing from a scan is
indistinguishable from a deleted one, and in Echo mode a delete on the left is
replayed as a delete on the right.

`pairs.json` and the state snapshots are created automatically under
`%LocalAppData%\FolderSync\` (shared with the GUI; every one of those paths is
derived in `AppPaths` and nowhere else, `StateStore` included), not next to the
executable. Point Windows Task Scheduler at `sync.exe run <pairName>` for
scheduled syncing (this is essentially how SyncToy's own scheduling worked).

A snapshot reaches tens of megabytes on a large pair, so removing a pair in the
GUI deletes its snapshot too (`StateStore.Delete`), along with the record of its
last run — left behind, that would be picked up by the next pair created under
the same name and shown as that pair's own. Nothing sweeps for snapshots
with no matching pair, deliberately: a pair missing from `pairs.json` is not
proof it was deleted — a hand-edited or half-written `pairs.json`, or a profile
restored without it, all look identical to a deletion, and losing a snapshot
makes the next run a first run. So this only ever happens off an explicit
**Remove**. The CLI has no `remove`, so pairs deleted by hand-editing
`pairs.json` still leave their snapshot behind.

## Running the tests

```powershell
cd FolderSync
dotnet test
```

They also run in CI on every push and pull request — see
`.github/workflows/ci.yml`. That job builds the whole solution on
`windows-latest` with `-warnaserror`. Building there still matters for
`SyncEngine.Gui`: its view models are tested via `SyncEngine.ViewModels`, but the
XAML, the converters and the template wiring are only checked by compiling, and
that needs Windows.
The job also asserts how *many* tests ran, not just that they passed — a handful
adapt to the machine rather than failing on it (`LongPathTests` need the
OS-wide `LongPathsEnabled`, two `ScanPairTests` need an unused drive letter, and
the unreadable-folder test denies itself read access), so a suite that quietly
shrank would otherwise look exactly like a healthy one.

`DiffEngineTests` covers all three modes against the scenarios that matter most:
new/modified/deleted files on one side, unchanged files, files deleted on both
sides since the last run (no-op), both delete-vs-modify combinations (always a
conflict — there's no file left to hash, and a delete and an edit are genuinely
different intents), and the hash-comparer wiring itself: cases where the quick
size/timestamp check and the hash comparer disagree, confirming the hash wins,
plus a check that the comparer is never invoked unless both sides actually
changed (it does real disk I/O in production, so it shouldn't run needlessly).
`DiffEngineTests` stays pure/in-memory throughout — the comparer is a fake
delegate, not real hashing — so it runs in milliseconds. `ScannerFilesDifferTests`
separately exercises the real `Scanner.FilesDiffer` against actual temp files on
disk, including the case QuickEquals can't catch: identical size and timestamp
with genuinely different content.

## Building & running the GUI

The GUI needs the **Windows App SDK** workload, which requires Visual Studio 2022
(the ".NET Desktop Development" + "Windows application development" workloads)
or the standalone Windows App SDK tooling — it's not something `dotnet build`
alone will have everything for on a fresh machine.

```powershell
cd FolderSync
dotnet build SyncEngine.Gui\SyncEngine.Gui.csproj -r win-x64
```

Or just open `FolderSync.sln` in Visual Studio and run `SyncEngine.Gui` — that's
the more reliable path the first time, since VS will offer to install any
missing Windows App SDK components for you.

The GUI reads and writes the **same** `pairs.json` and state snapshots as the
CLI (`SyncEngine.Cli`), so a pair added in one shows up in the other — they're
two front-ends over the same engine and the same on-disk state, not separate
tools. The window has a pairs list on the left; selecting a pair shows an
editable name/paths/mode form, a line saying when the pair last ran and what that
run did, a Preview/Run pair of buttons, a table of planned changes (with conflicts
visually flagged, and any file a run could not apply marked with the reason), and
a status line. Preview and Run both use the
hash-backed conflict check described above, run off the UI thread so the window
doesn't freeze during a scan.

The GUI labels the two folders **Source Folder** and **Destination Folder**.
These are the same two sides the CLI calls `--left` and `--right`, and the same
`LeftPath`/`RightPath` stored in `pairs.json` — only the on-screen wording
differs. The engine keeps the neutral left/right vocabulary because in **Sync**
mode neither side is the source; the GUI names them for the common case, where
one folder is the original and the other is the copy.

The form's **Exclude** box takes one pattern per line, using the same syntax as
the CLI's `--exclude` (see [Excluding files and folders](#excluding-files-and-folders)),
It is saved with the rest of the pair when you click Save.

The gear button beside the pairs list opens **Settings → Appearance**, which
switches the window between four colour themes — Blue (the default), Purple,
Green and Grey. The choice takes effect immediately, no restart, and is kept in
`settings.json` next to `pairs.json`. Adding a fifth theme is one entry in
`AppTheme.All`; the dialog and the brushes follow from there.

## Known gaps / next steps

- ~~**Long path support**~~ — not a gap after all. `System.IO` converts to the `\\?\`
  extended form itself, so scanning, copying and hashing past `MAX_PATH` already worked;
  measured good to 440 characters, and pinned by `LongPathTests`. `app.manifest` now
  declares `longPathAware` as well, which covers the Win32 and WinRT surfaces that don't
  go through `System.IO` — the folder picker above all — so a deep folder can be *chosen*
  and not merely synced. Both rely on the OS-wide `LongPathsEnabled`.
- ~~**Symlinks/junctions**~~ — fixed. `Scanner`'s `ShouldRecursePredicate` no longer
  descends into a junction or directory symlink, so a link pointing at its own
  ancestor can't send the walk round forever, and a link out of the tree can't drag
  files in from elsewhere. The test is `DirectoryInfo.LinkTarget` rather than the
  reparse-point attribute, because OneDrive placeholders, deduplicated volumes and
  WIM-backed files all carry that attribute without being links, and hiding their
  contents would read as a deletion. Pinned by `ScannerWalkTests`. File symlinks are
  deliberately untouched: they are copied by content, like any other file.
- ~~**GUI polish**~~ — fixed, in two parts.

  Each pair now keeps a record of its most recent run — when it finished, how many
  files were applied, failed and left in conflict, whether it was cancelled, and
  which files failed with the reason for each. The last-run line reads
  "Last run: Sun 13 Dec 2026, 12:55 (2 hr ago) — 12 applied, 3 failed", with a
  Details button beside it, shown only when there are failures, listing them. It
  lives in its own small `<pair>.lastrun.json` rather than in the snapshot, which
  runs to megabytes; it records failures only, capped, since a run copying a hundred
  thousand files should not write a hundred thousand lines; `StateStore.Rename` moves
  it and `Delete` removes it, or a pair made under a name used before would show a
  stranger's run as its own; and it fails soft where a corrupt snapshot throws, so an
  unreadable history file can never stop a pair syncing.

  Only the **last** run is kept, by choice rather than as a gap. A list of past runs
  is a larger feature and buys little while runs are started by hand with someone
  watching; if scheduled runs ever land, that is when it earns its keep.

  The part that bit hardest came first. `ActionExecutor` collects the
  *text* of each per-file error, and `MainViewModel` used to reduce it to a count, so
  the reason a file failed — locked, access denied, path too long — was gathered and
  thrown away, leaving the CLI better informed than the window. No new panel was
  needed to fix it: a run ends by rescanning, and a file that failed to copy still
  differs, so it comes straight back into the plan list, where it used to look exactly
  like a file that was never attempted. Each failure is now carried onto the row for
  its own file and shown in the Reason column with a warning mark, the whole message
  on the row's tooltip since the column trims to fit, and it clears on the next
  Preview. Two faults found alongside it: the run's result was written *before* that
  closing rescan and overwritten by the summary it wrote, so "Done. Applied 12…" only
  ever appeared when a run was cancelled; and `Skipped` counted the same files the
  error list already held, so one sentence reported three failures as six.
- **Editing pairs from the CLI** — there is no `remove` or `rename`. Exclude patterns
  are the exception: see `sync exclude`.
- **Real-time mode** — a `FileSystemWatcher`-based mode that debounces changes and
  triggers a mini-sync, as an alternative to scheduled/manual runs.
- **Test coverage is uneven** — the CLI has no tests at all. `ActionExecutor` *is*
  covered now: `ActionExecutorTests` goes at both copy directions, both delete
  directions, conflicts, path handling, overwriting and every failure path, which
  matters because it is the only code that writes to disk and a transposed argument
  there deletes the wrong folder. The view models *are* covered now too: they moved to
  `SyncEngine.ViewModels`, which `SyncEngine.Tests` can reference, including the
  round-trip that stops a pair's excludes being erased on save. What remains
  untestable is the XAML itself — bindings, converters and template wiring are only
  exercised by running the app.
- ~~**No CI**~~ — done: `.github/workflows/ci.yml` builds and tests every push
  and pull request. See [Running the tests](#running-the-tests).
