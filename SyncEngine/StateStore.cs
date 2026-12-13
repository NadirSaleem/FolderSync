using System.Text.Json;

namespace FolderSync.Engine;

/// <summary>
/// Stores the last-known state of both sides of a folder pair between runs.
/// This is what lets the diff engine distinguish "deleted since last run"
/// from "never existed on this side".
/// </summary>
public sealed class StateStore
{
    private readonly string _stateDirectory;

    /// <param name="stateDirectory">
    /// Where to keep the snapshots. Defaults to <see cref="AppPaths.StateDirectoryPath"/> —
    /// taken from there rather than worked out again from the user's profile, so the app's
    /// data can't end up split between two locations. Tests pass a temporary directory.
    /// </param>
    public StateStore(string? stateDirectory = null)
    {
        _stateDirectory = stateDirectory ?? AppPaths.StateDirectoryPath;

        Directory.CreateDirectory(_stateDirectory);
    }

    /// <summary>
    /// The folder the snapshots are kept in. Exposed so the choice of folder can be checked
    /// rather than taken on trust — this used to be derived here as well as in
    /// <see cref="AppPaths"/>, and the two drifting apart is the exact failure this guards.
    /// </summary>
    public string StateDirectory => _stateDirectory;

    public PairSnapshot Load(string pairName)
    {
        var path = SnapshotPath(pairName);

        if (!File.Exists(path))
            return new PairSnapshot();

        var json = File.ReadAllText(path);

        try
        {
            return JsonSerializer.Deserialize<PairSnapshot>(json) ?? new PairSnapshot();
        }
        catch (JsonException ex)
        {
            // Deliberately not recovered from by returning an empty snapshot. The diff engine
            // can't tell an empty snapshot from a damaged one, and treating this as empty
            // would quietly turn the run into a first run — which can't detect deletions, so
            // a file deleted on one side gets copied back from the other instead of being
            // removed. Stopping with the path to delete is the honest outcome.
            throw new CorruptSnapshotException(pairName, path, ex);
        }
    }

    public void Save(string pairName, PairSnapshot snapshot)
    {
        var path = SnapshotPath(pairName);
        var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });

        // Write beside the snapshot and swap it in, rather than writing over it. A snapshot
        // runs to tens of megabytes on a large pair, so writing in place leaves a wide window
        // in which a crash, a kill or a power cut truncates it — and a truncated snapshot is
        // worse than no snapshot at all: Load throws on the next run, and clearing it to
        // recover makes that run a "first run", which can't tell a deletion from a file that
        // never existed. The rename is atomic on NTFS, so a reader sees either the whole old
        // snapshot or the whole new one. ActionExecutor.CopyFile guards destinations the same
        // way, for the same reason.
        var tempPath = path + Scanner.TempFileSuffix;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                // Get the bytes onto the disk before the rename publishes them: without this,
                // a power cut can leave the rename durable but the contents behind it not.
                stream.Flush(flushToDisk: true);
            }

            SwapIntoPlace(tempPath, path);
        }
        finally
        {
            // Nothing to remove on the happy path — the rename consumed it.
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>
    /// Carries a pair's state over to its new name, so renaming a pair doesn't make the
    /// next run look like a first run (which can't detect deletions). Returns false — and
    /// moves nothing — if some other pair already has state under the new name.
    /// </summary>
    public bool Rename(string oldName, string newName)
    {
        var oldPath = SnapshotPath(oldName);
        var newPath = SnapshotPath(newName);

        if (oldPath == newPath)
            return true;

        // A case-only rename is the same file on Windows, so "exists" doesn't mean a clash.
        var caseOnly = string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && File.Exists(newPath))
            return false;

        if (File.Exists(oldPath))
            File.Move(oldPath, newPath);

        // The run summary follows the pair it describes, or renaming a pair would silently
        // lose what its last run did. Checked separately rather than assumed to sit beside
        // the snapshot: a cancelled run writes the summary and deliberately skips the
        // snapshot, so a pair can have one without the other. Overwrites, because anything
        // already under the new name belongs to no pair — this rename is taking that name.
        var oldSummary = RunSummaryPath(oldName);
        if (File.Exists(oldSummary))
            File.Move(oldSummary, RunSummaryPath(newName), overwrite: true);

        return true;
    }

    /// <summary>
    /// Discards a pair's saved state. Call this when a pair is deleted, not merely renamed —
    /// a snapshot runs to tens of megabytes on a large pair, and without this it stays on
    /// disk forever under a name nothing refers to any more.
    /// </summary>
    /// <remarks>
    /// Deliberately not a sweep of "every snapshot with no matching pair". A pair missing
    /// from pairs.json is not proof it was deleted: a hand-edited or half-written pairs.json,
    /// or a profile restored without it, would all look identical to a deletion and would
    /// take the sync history with them. Losing a snapshot makes the next run a first run,
    /// which cannot tell a deletion from a file that never existed — so this only ever runs
    /// off an explicit "remove this pair".
    /// </remarks>
    public void Delete(string pairName)
    {
        var path = SnapshotPath(pairName);
        if (File.Exists(path))
            File.Delete(path);

        // Goes with it. Left behind, it would be picked up by the next pair created under
        // the same name and shown as that pair's own last run.
        var summary = RunSummaryPath(pairName);
        if (File.Exists(summary))
            File.Delete(summary);
    }

    /// <summary>
    /// Records what a run did. Its own small file rather than a field on the snapshot: a
    /// snapshot runs to megabytes — 3.4 MB for a music library here — and appending a few
    /// counts should not rewrite all of it, nor should reading them back deserialize every
    /// file entry.
    /// </summary>
    /// <remarks>
    /// Never throws. This is called when a run has already finished and done its work, and
    /// failing to write a line of history is not a reason to report that run as failed.
    /// </remarks>
    public void SaveRunSummary(string pairName, RunSummary summary)
    {
        try
        {
            File.WriteAllText(
                RunSummaryPath(pairName),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// What the pair's last run did, or null if it has never run or the record cannot be
    /// read.
    /// </summary>
    /// <remarks>
    /// Soft on failure, unlike <see cref="Load"/>, which throws on a corrupt snapshot. The
    /// asymmetry is deliberate: losing a snapshot leaves the next run unable to tell a
    /// deletion from a file that was never there, while losing this costs one line of text.
    /// Throwing here would let an unreadable history file stop a pair syncing at all.
    /// </remarks>
    public RunSummary? LoadRunSummary(string pairName)
    {
        var path = RunSummaryPath(pairName);
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<RunSummary>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// When the pair was last run, or null if it never has been. Uses the snapshot file's
    /// write time (it's only written at the end of a run) so we don't have to deserialize
    /// what can be a multi-megabyte file just to read one timestamp.
    /// </summary>
    public DateTime? GetLastRunUtc(string pairName)
    {
        var path = SnapshotPath(pairName);
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
    }

    /// <summary>
    /// Windows refuses to replace a file another process holds open — an antivirus scanner
    /// or search indexer passing over the snapshot is enough, and the old write-in-place
    /// survived that. Give such a holder a moment to let go rather than failing the save over
    /// it. If it never lets go the exception stands, and the previous snapshot is still there.
    /// </summary>
    private static void SwapIntoPlace(string tempPath, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException && attempt < SwapAttempts)
            {
                Thread.Sleep(SwapRetryDelayMs * attempt * attempt);
            }
        }
    }

    private const int SwapAttempts = 4;
    private const int SwapRetryDelayMs = 50;

    private string SnapshotPath(string pairName) =>
        Path.Combine(_stateDirectory, $"{SanitizeFileName(pairName)}.json");

    private string RunSummaryPath(string pairName) =>
        Path.Combine(_stateDirectory, $"{SanitizeFileName(pairName)}.lastrun.json");

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}

/// <summary>
/// The last-known state of both sides of a folder pair, as of the previous run.
/// </summary>
public sealed class PairSnapshot
{
    public Dictionary<string, FileState> Left { get; set; } = new();
    public Dictionary<string, FileState> Right { get; set; } = new();
    public DateTime LastRunUtc { get; set; }
}

/// <summary>
/// A pair's saved state exists but can't be read back. Recovery is a decision for the user,
/// not something to paper over: deleting the snapshot makes the next run a first run, which
/// can't detect deletions, so anything deleted on one side since the last run would be
/// copied back from the other rather than removed.
/// </summary>
public sealed class CorruptSnapshotException : Exception
{
    public CorruptSnapshotException(string pairName, string snapshotPath, Exception inner)
        : base($"The saved state for '{pairName}' is damaged and can't be read ({inner.Message}). "
             + $"Delete '{snapshotPath}' to carry on — the next run is then treated as a first "
             + "run for this pair, which can't detect files deleted since the last one.", inner)
    {
        PairName = pairName;
        SnapshotPath = snapshotPath;
    }

    public string PairName { get; }
    public string SnapshotPath { get; }
}
