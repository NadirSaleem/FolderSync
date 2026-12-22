# FolderSync

[![CI](https://github.com/NadirSaleem/FolderSync/actions/workflows/ci.yml/badge.svg)](https://github.com/NadirSaleem/FolderSync/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A modern, maintained replacement for SyncToy's folder-pair sync model, built for
Windows 11 on .NET 10 — a core engine, CLI, and WinUI 3 GUI.

## Install

Download the latest `FolderSyncSetup.msi` from the
[Releases page](https://github.com/NadirSaleem/FolderSync/releases/latest) and run
it. It installs to `%LocalAppData%\Programs\FolderSync` with Desktop and Start Menu
shortcuts, and needs no admin rights or UAC prompt.

<details>
<summary><b>Building the installer from source</b></summary>

Needs Windows 11, the .NET 10 SDK, the Windows App SDK workload (Visual Studio
2022's ".NET Desktop Development" and "Windows application development" workloads,
or the standalone Windows App SDK tooling), and the `wix` global tool:

```powershell
dotnet tool install --global wix --version 5.0.2
wix extension add WixToolset.UI.wixext/5.0.2 --global
```

Then:

```powershell
cd FolderSync\FsyncInstaller
.\build.ps1
```

This publishes a self-contained GUI build — whose output is `FolderSync.exe`, since
the project name and the executable name differ — and produces
`FsyncInstaller\FolderSyncSetup.msi`, which is gitignored rather than committed.

`build.ps1` takes the version from `<Version>` in `SyncEngine.Gui.csproj`, so
**bump it there before each install** (or pass `-Version X.Y.Z.W` for a one-off).
Windows Installer blocks an equal-or-lower version as a downgrade, and silently
skips any file whose version already matches — so an unbumped rebuild reports
success while leaving the old binaries in place. Check what is installed with:

```powershell
(Get-Item "$env:LOCALAPPDATA\Programs\FolderSync\FolderSync.exe").VersionInfo.ProductVersion
```

</details>

## How sync decides

Each run scans both folders, loads the last-known snapshot, diffs them, and shows a
plan. **Preview** touches nothing. **Run** applies the plan, then saves a fresh
snapshot so the next diff is accurate.

| Mode | Behaviour |
| --- | --- |
| **Echo** | Left is master; right mirrors it exactly, deletes included. |
| **Contribute** | Echo, but never deletes on the right. |
| **Sync** | Changes propagate whichever direction they happened. A file changed on *both* sides since the last run is checked against a SHA-256 hash of both copies before being flagged as a conflict — a size or timestamp mismatch alone isn't proof the content differs, and a match alone isn't proof it doesn't. |

Comparison is size and timestamp by default; hashing happens only when both sides
changed. **Sync** compares each side against the snapshot to classify files as new,
modified, deleted or unchanged. **Echo** and **Contribute** compare the two sides
directly against each other and ignore the snapshot.

A **missing** folder fails the scan; an **empty** one does not. An empty left side
means every file that was there is gone, which Echo faithfully reproduces by
deleting the right — so a pair whose source folder failed to mount would otherwise
wipe its own backup. Echo and Contribute need the left present, since that is what
the plan derives from; Sync needs both. A destination that doesn't exist yet is
created, as long as its drive is reachable.

Run a new **Sync** pair once even when it is already in sync. Without a snapshot
there is nothing to compare against, so a file you later delete on one side looks
like a file that is *new on the other*, and gets copied back rather than removed.
Echo and Contribute are unaffected, since their diff never reads the snapshot.

### Settling conflicts

A conflict is never resolved automatically — the two sides disagree and only you
know which is right. Left alone it is reported and skipped, every run, so a conflict
you ignore stays visible rather than being decided for you.

| Resolution | What it does |
| --- | --- |
| *(none)* | Report and skip. The default. |
| `left` | The left side's state wins. |
| `right` | The right side's state wins. |
| `newer` | Whichever file was written most recently wins. |

Keeping a side means that side's **state** wins, not merely its copy of the file: if
that side deleted the file, the deletion is what propagates. That matters for the
second shape a conflict comes in — one side edited the file while the other deleted
it.

`newer` cannot settle every conflict. A deletion carries no timestamp, so an edit
against a deletion has nothing to compare, and two files written in the same moment
have no newer side. Both stay conflicts rather than being guessed at.

In the **GUI**, each conflict row has a dropdown; choosing an option rewrites the row
to show the copy or delete it became, so you can see what Run will do before running
it. Rows are settled one at a time — the choice is per file, not per pair. In the
**CLI**, pass `--resolve left|right|newer` to `preview` or `run`.

## CLI

```powershell
sync list                                     # show configured pairs
sync add Docs "C:\Users\you\Documents" "D:\Backup\Documents" Sync
sync preview Docs
sync run Docs --resolve newer
```

`add` takes a mode of `Echo`, `Sync` or `Contribute`. There is no `remove` or
`rename` — see [Known gaps](#known-gaps).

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

An excluded folder is skipped rather than walked, so its contents cost nothing at all
to ignore — excluding a `node_modules` of 5,000 files took a scan of that tree from
89 ms to 1.6 ms. A folder that can't be read still fails the scan rather than being
quietly skipped, because a file missing from a scan is indistinguishable from a
deleted one.

### Scheduling

Point Windows Task Scheduler at `sync.exe run <pairName>` — essentially how SyncToy's
own scheduling worked.

## GUI

The window has a pairs list on the left. Selecting a pair shows an editable
name/paths/mode form, a line saying when the pair last ran and what that run did, a
Preview/Run pair of buttons, a table of planned changes, and a status line. Conflicts
are flagged with a dropdown to settle them, and any file a run could not apply is
marked on its own row with the reason. Both buttons use the hash-backed conflict
check described above, and scan off the UI thread so the window doesn't freeze.

The form labels the two folders **Source Folder** and **Destination Folder**. These
are the same sides the CLI calls `--left` and `--right`, and the same
`LeftPath`/`RightPath` stored in `pairs.json` — only the wording differs. The engine
keeps the neutral vocabulary because in **Sync** mode neither side is the source.

The **Exclude** box takes one pattern per line, using the same syntax as the CLI's
`--exclude`, and is saved with the rest of the pair. The gear button beside the pairs
list opens **Settings → Appearance**, which switches between six colour themes —
Blue (the default), Purple, Green, Grey, Aqua and Orange — taking effect immediately
and remembered in `settings.json`. Aqua and Orange are matched to the two folders in
the app icon and are noticeably lighter than the other four.

## Shared configuration

Both front-ends read and write the same `pairs.json`, `settings.json` and state
snapshots under `%LocalAppData%\FolderSync\`, created automatically rather than
living next to the executable, so a pair added in one tool shows up in the other.

A snapshot reaches tens of megabytes on a large pair, so removing a pair in the GUI
deletes its snapshot and its last-run record too. Nothing sweeps for snapshots with
no matching pair — deliberately; see
[CONTRIBUTING.md](CONTRIBUTING.md#why-nothing-sweeps-orphaned-snapshots). The CLI has
no `remove`, so pairs deleted by hand-editing `pairs.json` leave their snapshot
behind.

## Build & test

Requires the .NET 10 SDK. The GUI additionally needs the Windows App SDK workload
(see [Install](#install)); opening `FolderSync.sln` in Visual Studio is the easier
first run, since it offers to install anything missing.

```powershell
cd FolderSync
dotnet build
dotnet test
```

CI builds the whole solution on `windows-latest` with `-warnaserror` and runs the
tests on every push and pull request — see `.github/workflows/ci.yml`.

For the project layout and the reasoning behind the engine's design, see
[CONTRIBUTING.md](CONTRIBUTING.md).

## Known gaps

- **Editing pairs from the CLI** — there is no `remove` or `rename`. Exclude
  patterns are the exception: see `sync exclude`.
- **Real-time mode** — a `FileSystemWatcher`-based mode that debounces changes and
  triggers a mini-sync, as an alternative to scheduled or manual runs.
- **The CLI has no tests** — the engine and the view models are well covered;
  `Program.cs` is not. The XAML stays untestable either way: bindings, converters and
  template wiring are only exercised by running the app.

Previously listed here and since closed: long path support and symlink/junction
handling (both fixed and pinned by tests), GUI run reporting
([1.2.10.0](https://github.com/NadirSaleem/FolderSync/releases/tag/v1.2.10.0),
[1.2.11.0](https://github.com/NadirSaleem/FolderSync/releases/tag/v1.2.11.0)), and CI.
