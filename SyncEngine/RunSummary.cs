namespace FolderSync.Engine;

/// <summary>One file a run could not apply, and why.</summary>
public sealed record RunFailure(string RelativePath, string Message);

/// <summary>
/// What the last run of a pair did. The plan list marks each file a run could not apply and
/// why, but the next Preview clears those marks and closing the window loses them outright —
/// so without this there is no answer to "what happened when I ran this yesterday".
///
/// Only the most recent run is kept, deliberately. A list of past runs is a bigger feature
/// and buys little while runs are started by hand, with someone watching.
///
/// Applied files are not recorded, only failures. A run copying a hundred thousand files
/// would otherwise write a hundred thousand lines, and what is worth keeping is what did not
/// work. Failures are capped for the same reason, with the remainder counted.
/// </summary>
public sealed class RunSummary
{
    /// <summary>
    /// How many failures are written down. A pair whose destination has gone offline fails
    /// on every file at once, and the whole point of this file is that it stays small.
    /// </summary>
    public const int MaxFailuresKept = 50;

    public DateTime FinishedUtc { get; set; }
    public int Applied { get; set; }
    public int Failed { get; set; }
    public int Conflicts { get; set; }

    /// <summary>True if the run was stopped part-way. The counts are then what it managed.</summary>
    public bool Cancelled { get; set; }

    public List<RunFailure> Failures { get; set; } = new();

    /// <summary>Failures beyond <see cref="MaxFailuresKept"/>, counted but not written down.</summary>
    public int FailuresNotKept { get; set; }

    public static RunSummary From(ExecutionResult result, DateTime finishedUtc) => new()
    {
        FinishedUtc = finishedUtc,
        Applied = result.Applied,
        Failed = result.Failed,
        Conflicts = result.Conflicts,
        Cancelled = result.Cancelled,
        Failures = result.Errors
            .Take(MaxFailuresKept)
            .Select(error => new RunFailure(error.RelativePath, error.Message))
            .ToList(),
        FailuresNotKept = Math.Max(0, result.Errors.Count - MaxFailuresKept)
    };
}
