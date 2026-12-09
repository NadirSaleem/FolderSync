namespace FolderSync.Engine;

/// <summary>
/// How to settle a file that changed on both sides since the last run.
/// </summary>
public enum ConflictResolution
{
    /// <summary>Report it and change nothing. The default, and the only safe one to assume.</summary>
    Ask,

    /// <summary>The left side's current state wins — including a deletion on the left.</summary>
    KeepLeft,

    /// <summary>The right side's current state wins — including a deletion on the right.</summary>
    KeepRight,

    /// <summary>
    /// Whichever file was written more recently wins. Can't settle a conflict between an
    /// edit and a deletion, because a deletion leaves no timestamp to compare against.
    /// </summary>
    KeepNewer
}

/// <summary>
/// Turns the conflicts in a plan into concrete actions. Kept apart from <see cref="DiffEngine"/>
/// deliberately: the diff engine decides what is true about the two folders, which doesn't
/// depend on anyone's preference, while this applies a preference to what it found. That split
/// is what lets the GUI resolve conflicts one row at a time after the plan is already on screen.
/// </summary>
public static class ConflictResolver
{
    /// <summary>
    /// The action that settles <paramref name="conflict"/> under <paramref name="resolution"/>,
    /// or null to leave it for a human. Reads the two files to decide, so it reflects what is on
    /// disk now rather than what was there when the plan was built.
    /// </summary>
    public static SyncAction? Resolve(FolderPair pair, SyncAction conflict, ConflictResolution resolution)
    {
        if (conflict.Type != ActionType.Conflict)
            throw new ArgumentException($"Not a conflict: {conflict.Type}.", nameof(conflict));

        if (resolution == ConflictResolution.Ask)
            return null;

        var relative = conflict.RelativePath.Replace('/', Path.DirectorySeparatorChar);
        var leftExists = File.Exists(Path.Combine(pair.LeftPath, relative));
        var rightExists = File.Exists(Path.Combine(pair.RightPath, relative));

        // Both sides gone since the plan was built — there is nothing left to reconcile.
        if (!leftExists && !rightExists)
            return null;

        return resolution switch
        {
            ConflictResolution.KeepLeft => leftExists
                ? Act(ActionType.CopyLeftToRight, conflict, "conflict — kept the left copy")
                : Act(ActionType.DeleteOnRight, conflict, "conflict — kept the deletion on the left"),

            ConflictResolution.KeepRight => rightExists
                ? Act(ActionType.CopyRightToLeft, conflict, "conflict — kept the right copy")
                : Act(ActionType.DeleteOnLeft, conflict, "conflict — kept the deletion on the right"),

            ConflictResolution.KeepNewer => ResolveByAge(pair, conflict, leftExists, rightExists),

            _ => null
        };
    }

    /// <summary>
    /// The plan with every conflict it can settle replaced by the action that settles it.
    /// Conflicts it can't settle are kept as conflicts, so they are still reported rather than
    /// quietly dropped. Everything that was not a conflict passes through untouched.
    /// </summary>
    public static List<SyncAction> ResolveAll(
        FolderPair pair, IEnumerable<SyncAction> plan, ConflictResolution resolution)
    {
        var resolved = new List<SyncAction>();

        foreach (var action in plan)
        {
            if (action.Type != ActionType.Conflict)
            {
                resolved.Add(action);
                continue;
            }

            resolved.Add(Resolve(pair, action, resolution) ?? action);
        }

        return resolved;
    }

    private static SyncAction? ResolveByAge(
        FolderPair pair, SyncAction conflict, bool leftExists, bool rightExists)
    {
        // An edit against a deletion: there is no "when" on a deletion to weigh the edit
        // against, so age can't choose. Left as a conflict rather than guessed at.
        if (!leftExists || !rightExists)
            return null;

        var relative = conflict.RelativePath.Replace('/', Path.DirectorySeparatorChar);
        var leftWritten = File.GetLastWriteTimeUtc(Path.Combine(pair.LeftPath, relative));
        var rightWritten = File.GetLastWriteTimeUtc(Path.Combine(pair.RightPath, relative));

        // Equal timestamps with differing content is a real possibility — a copy that
        // preserved the time, then an edit on one side that landed in the same second. There
        // is no newer side to pick, so this stays a conflict too.
        if (leftWritten == rightWritten)
            return null;

        return leftWritten > rightWritten
            ? Act(ActionType.CopyLeftToRight, conflict, "conflict — the left copy is newer")
            : Act(ActionType.CopyRightToLeft, conflict, "conflict — the right copy is newer");
    }

    private static SyncAction Act(ActionType type, SyncAction conflict, string reason) =>
        new() { Type = type, RelativePath = conflict.RelativePath, Reason = $"{reason} ({conflict.Reason})" };
}
