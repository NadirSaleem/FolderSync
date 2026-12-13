using System.Text.Json;
using FolderSync.Engine;

// Usage:
//   sync list                                     - show configured pairs
//   sync preview <pairName>                       - show what would change, apply nothing
//   sync run <pairName> [--resolve left|right|newer]
//                                                 - apply changes, optionally settling conflicts
//   sync add <name> <leftPath> <rightPath> <mode> - add a pair to pairs.json (Echo|Sync|Contribute),
//                                                   optionally --exclude <pattern>
//   sync exclude <pairName> ...                   - show or change a pair's exclude patterns
//
// Pairs are stored in pairs.json under %LocalAppData%\FolderSync, shared with the GUI.

var pairsFilePath = AppPaths.PairsFilePath;
var pairs = LoadPairs(pairsFilePath);
var store = new StateStore();

if (args.Length == 0)
{
    PrintUsage();
    return 1;
}

switch (args[0].ToLowerInvariant())
{
    case "list":
        ListPairs(pairs);
        return 0;

    case "add":
        if (!TryParseAdd(args, out var newPair, out var addError))
        {
            Console.WriteLine(addError);
            return 1;
        }
        pairs.Add(newPair);
        SavePairs(pairsFilePath, pairs);
        Console.WriteLine($"Added pair '{newPair.Name}'.");
        return 0;

    case "exclude":
        return EditExcludes(pairs, pairsFilePath, args);

    case "preview":
    case "run":
        if (args.Length < 2)
        {
            Console.WriteLine($"Usage: sync {args[0]} <pairName> [--resolve left|right|newer]");
            return 1;
        }
        if (!TryParseResolution(args, out var resolution, out var resolveError))
        {
            Console.WriteLine(resolveError);
            return 1;
        }
        return RunPair(pairs, store, args[1], apply: args[0] == "run", resolution);

    default:
        PrintUsage();
        return 1;
}

bool ContentsDiffer(FolderPair pair, string relativePath)
{
    try
    {
        return Scanner.FilesDiffer(pair.LeftPath, pair.RightPath, relativePath);
    }
    catch (Exception ex)
    {
        // Can't prove the files are identical, so don't assume they are — flag it as a
        // conflict rather than risk silently dropping one side's changes.
        Console.WriteLine($"  WARNING: could not hash '{relativePath}' ({ex.Message}); treating as conflict.");
        return true;
    }
}

bool TryParseResolution(string[] arguments, out ConflictResolution resolution, out string error)
{
    resolution = ConflictResolution.Ask;
    error = "";

    for (var i = 2; i < arguments.Length; i++)
    {
        if (!arguments[i].Equals("--resolve", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Unexpected argument '{arguments[i]}'. "
                  + $"Usage: sync {arguments[0]} <pairName> [--resolve left|right|newer]";
            return false;
        }

        if (i + 1 >= arguments.Length)
        {
            error = "--resolve needs a value: left, right or newer.";
            return false;
        }

        switch (arguments[++i].ToLowerInvariant())
        {
            case "left": resolution = ConflictResolution.KeepLeft; break;
            case "right": resolution = ConflictResolution.KeepRight; break;
            case "newer": resolution = ConflictResolution.KeepNewer; break;
            default:
                error = $"Unknown --resolve value '{arguments[i]}'. Use left, right or newer.";
                return false;
        }
    }

    return true;
}

int RunPair(List<FolderPair> pairList, StateStore stateStore, string name, bool apply,
            ConflictResolution resolution = ConflictResolution.Ask)
{
    var pair = pairList.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (pair is null)
    {
        Console.WriteLine($"No pair named '{name}'. Run 'sync list' to see configured pairs.");
        return 1;
    }

    Dictionary<string, FileState> currentLeft, currentRight;
    try
    {
        (currentLeft, currentRight) = Scanner.ScanPair(pair);
    }
    catch (PairNotReadyException ex)
    {
        // A folder this pair depends on is unavailable. Say which and why: left alone, a
        // missing side scans as empty and Echo turns that into deleting the other side.
        Console.WriteLine(ex.Message);
        return 1;
    }

    PairSnapshot snapshot;
    try
    {
        snapshot = stateStore.Load(pair.Name);
    }
    catch (CorruptSnapshotException ex)
    {
        // Say what's wrong and what to do about it, rather than dying with a stack trace.
        Console.WriteLine(ex.Message);
        return 1;
    }

    var plan = DiffEngine.BuildPlan(pair, currentLeft, currentRight, snapshot, relPath => ContentsDiffer(pair, relPath));

    // Settle conflicts before anything is printed, so the preview shows what would actually
    // happen rather than a list of conflicts followed by a separate explanation.
    if (resolution != ConflictResolution.Ask)
        plan = ConflictResolver.ResolveAll(pair, plan, resolution);

    if (plan.Count == 0)
    {
        Console.WriteLine("Already in sync — nothing to do.");

        if (!apply)
            return 0;

        // Still record the state. Returning here without saving was how a pair that was
        // already in sync never got a snapshot at all. That only changes what happens in
        // Sync mode, the one mode whose diff consults the snapshot: without one it can't
        // tell a deletion from a file that was never on that side, so deleting a file
        // would see it copied back from the other side instead of removed. Echo and
        // Contribute compare the two sides against each other and ignore the snapshot
        // entirely, so for them this is only state kept ready in case the mode changes.
        // Both sides were just scanned and agree, so the scans we already have are the
        // snapshot; nothing changed on disk, so there is nothing to re-read.
        stateStore.Save(pair.Name, new PairSnapshot
        {
            Left = currentLeft,
            Right = currentRight,
            LastRunUtc = DateTime.UtcNow
        });
        Console.WriteLine(pair.Mode == SyncMode.Sync
            ? "Recorded the current state, so deletions can be detected next run."
            : "Recorded the current state.");
        return 0;
    }

    Console.WriteLine($"{plan.Count} change(s) for pair '{pair.Name}' ({pair.Mode} mode):");
    foreach (var action in plan)
        Console.WriteLine($"  [{action.Type,-16}] {action.RelativePath}  ({action.Reason})");

    var conflictCount = plan.Count(a => a.Type == ActionType.Conflict);
    if (conflictCount > 0)
    {
        Console.WriteLine($"\n{conflictCount} conflict(s) will be skipped.");
        Console.WriteLine(resolution == ConflictResolution.Ask
            ? "Pass --resolve left|right|newer to settle them."
            : "--resolve newer can't settle an edit against a deletion, or two files written at "
              + "the same moment. Use --resolve left or --resolve right for these.");
    }

    if (!apply)
    {
        Console.WriteLine("\n(Preview only — nothing was changed. Run 'sync run " + name + "' to apply.)");
        return 0;
    }

    var result = ActionExecutor.Apply(pair, plan, a => Console.WriteLine($"Applying: {a.RelativePath}"));

    Console.WriteLine($"\nDone. Applied {result.Applied}, failed {result.Failed}, conflicts {result.Conflicts}.");
    foreach (var error in result.Errors)
        Console.WriteLine($"  ERROR: {error}");

    // Written here as well as in the GUI, and before the rescan below, which can return
    // early. The two front-ends share one set of pairs and one state folder, so a run
    // recorded by only one of them would leave the window showing a stale last run with
    // nothing to say it was stale.
    stateStore.SaveRunSummary(pair.Name, RunSummary.From(result, DateTime.UtcNow));

    // Re-scan after applying so the saved snapshot reflects the post-sync reality.
    try
    {
        var (newLeft, newRight) = Scanner.ScanPair(pair);
        stateStore.Save(pair.Name, new PairSnapshot
        {
            Left = newLeft,
            Right = newRight,
            LastRunUtc = DateTime.UtcNow
        });
    }
    catch (PairNotReadyException ex)
    {
        // A folder went away mid-run (drive pulled, say). Keep the old snapshot rather than
        // saving one built from a half-readable tree — a snapshot claiming files are gone
        // is what makes the *next* run delete them.
        Console.WriteLine($"\nApplied, but the state snapshot was not updated: {ex.Message}");
        return 1;
    }

    return result.Errors.Count > 0 ? 1 : 0;
}

void ListPairs(List<FolderPair> pairList)
{
    if (pairList.Count == 0)
    {
        Console.WriteLine("No pairs configured yet. Use 'sync add' to create one.");
        return;
    }

    foreach (var p in pairList)
    {
        Console.WriteLine($"{p.Name,-20} [{p.Mode,-10}] {p.LeftPath}  <->  {p.RightPath}");

        // Only worth a second line when the pair isn't on the defaults, so a plain list
        // stays one line per pair.
        var notes = new List<string>();
        if (p.ExcludePatterns.Count > 0)
            notes.Add($"excluding {string.Join(", ", p.ExcludePatterns)}");

        if (notes.Count > 0)
            Console.WriteLine($"{"",-20} {string.Join("; ", notes)}");
    }
}

/// <summary>
/// Parses 'sync add': four positional values in order, plus any number of --exclude
/// patterns, which may appear anywhere after the verb.
/// </summary>
bool TryParseAdd(string[] arguments, out FolderPair pair, out string error)
{
    pair = null!;
    error = string.Empty;

    var positional = new List<string>();
    var excludes = new List<string>();

    for (var i = 1; i < arguments.Length; i++)
    {
        switch (arguments[i].ToLowerInvariant())
        {
            case "--exclude":
                if (i + 1 >= arguments.Length)
                {
                    error = "--exclude needs a pattern, e.g. --exclude \"*.tmp\"";
                    return false;
                }
                excludes.Add(arguments[++i]);
                break;

            default:
                if (arguments[i].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Unknown option '{arguments[i]}'.";
                    return false;
                }
                positional.Add(arguments[i]);
                break;
        }
    }

    if (positional.Count != 4)
    {
        error = "Usage: sync add <name> <leftPath> <rightPath> <Echo|Sync|Contribute> "
              + "[--exclude <pattern>]...";
        return false;
    }

    if (!Enum.TryParse<SyncMode>(positional[3], ignoreCase: true, out var parsedMode))
    {
        error = "Mode must be one of: Echo, Sync, Contribute";
        return false;
    }

    pair = new FolderPair
    {
        Name = positional[0],
        LeftPath = positional[1],
        RightPath = positional[2],
        Mode = parsedMode,
        ExcludePatterns = excludes
    };
    return true;
}

/// <summary>
/// Shows or changes one pair's exclude patterns. With no options it just lists them, so
/// 'sync exclude Music' is a safe way to see what a pair currently skips.
/// </summary>
int EditExcludes(List<FolderPair> pairList, string path, string[] arguments)
{
    if (arguments.Length < 2)
    {
        Console.WriteLine("Usage: sync exclude <pairName> [--add <pattern>] [--remove <pattern>] [--clear]");
        return 1;
    }

    var name = arguments[1];
    var pair = pairList.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (pair is null)
    {
        Console.WriteLine($"No pair named '{name}'. Run 'sync list' to see configured pairs.");
        return 1;
    }

    var changed = false;

    for (var i = 2; i < arguments.Length; i++)
    {
        switch (arguments[i].ToLowerInvariant())
        {
            case "--add":
                if (i + 1 >= arguments.Length)
                {
                    Console.WriteLine("--add needs a pattern, e.g. --add \"*.tmp\"");
                    return 1;
                }

                var toAdd = arguments[++i];
                if (pair.ExcludePatterns.Any(p => p.Equals(toAdd, StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"'{toAdd}' is already excluded.");
                }
                else
                {
                    pair.ExcludePatterns.Add(toAdd);
                    changed = true;
                }
                break;

            case "--remove":
                if (i + 1 >= arguments.Length)
                {
                    Console.WriteLine("--remove needs a pattern.");
                    return 1;
                }

                var toRemove = arguments[++i];
                var match = pair.ExcludePatterns
                    .FirstOrDefault(p => p.Equals(toRemove, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    Console.WriteLine($"'{toRemove}' isn't in this pair's exclude list.");
                }
                else
                {
                    pair.ExcludePatterns.Remove(match);
                    changed = true;
                }
                break;

            case "--clear":
                if (pair.ExcludePatterns.Count > 0)
                {
                    pair.ExcludePatterns.Clear();
                    changed = true;
                }
                break;

            default:
                Console.WriteLine($"Unknown option '{arguments[i]}'.");
                return 1;
        }
    }

    if (changed)
        SavePairs(path, pairList);

    if (pair.ExcludePatterns.Count == 0)
    {
        Console.WriteLine($"'{pair.Name}' excludes nothing.");
        return 0;
    }

    Console.WriteLine($"'{pair.Name}' excludes:");
    foreach (var pattern in pair.ExcludePatterns)
        Console.WriteLine($"  {pattern}");

    return 0;
}

List<FolderPair> LoadPairs(string path)
{
    if (!File.Exists(path))
        return new List<FolderPair>();

    var json = File.ReadAllText(path);
    return JsonSerializer.Deserialize<List<FolderPair>>(json) ?? new List<FolderPair>();
}

void SavePairs(string path, List<FolderPair> pairList)
{
    var json = JsonSerializer.Serialize(pairList, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText(path, json);
}

void PrintUsage()
{
    Console.WriteLine("""
        FolderSync CLI

        Usage:
          sync list
          sync add <name> <leftPath> <rightPath> <Echo|Sync|Contribute>
                   [--exclude <pattern>]...
          sync exclude <pairName> [--add <pattern>] [--remove <pattern>] [--clear]
          sync preview <pairName> [--resolve left|right|newer]
          sync run <pairName> [--resolve left|right|newer]

        Conflicts:
          In Sync mode a file changed on both sides since the last run is a conflict, and
          is reported and skipped unless you say how to settle it. --resolve left keeps
          the left side's version, --resolve right keeps the right side's, and --resolve
          newer keeps whichever file was written last. "Left" and "right" mean that side's
          state wins outright, so if that side deleted the file, the deletion is what gets
          copied across. --resolve newer cannot settle an edit against a deletion (a
          deletion has no timestamp) or two files written at the same moment; those stay
          conflicts. Preview with the same flag first to see what it would do.

        Exclude patterns:
          A bare name matches files and folders at any depth, so "*.tmp", "Thumbs.db"
          and "node_modules" each skip every match in the tree. A pattern containing a
          slash is anchored at the top of the folder, so "bin\Debug" skips the top-level
          bin\Debug but leaves src\bin\Debug alone. Quote patterns containing * so the
          shell passes them through unchanged.
        """);
}
