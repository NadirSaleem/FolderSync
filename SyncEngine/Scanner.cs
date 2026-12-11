using System.IO.Enumeration;
using System.Security.Cryptography;

namespace FolderSync.Engine;

public static class Scanner
{
    /// <summary>Suffix of the in-progress copies <see cref="ActionExecutor"/> writes. Always
    /// skipped by scans so a leftover from a killed process is never synced as a real file.</summary>
    public const string TempFileSuffix = ".fsync-tmp";

    /// <summary>
    /// Scans <paramref name="rootPath"/> and returns the current state of every matching file,
    /// keyed by path relative to the root.
    /// </summary>
    /// <param name="onFileScanned">
    /// Invoked once per file as it's scanned, so a caller can surface a running "N files
    /// scanned" status. There's no reliable total to report against — this is a live
    /// counter, not a percentage.
    /// </param>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> fires mid-scan.</exception>
    /// <exception cref="DirectoryNotFoundException">
    /// If <paramref name="rootPath"/> does not exist. This deliberately does *not* scan as
    /// empty: an empty result means "every file here is gone", which Echo replays as deletions
    /// on the other side, so a folder that is merely absent (drive not mounted, folder renamed)
    /// would read as a folder whose contents were all deleted. Callers that can legitimately
    /// tolerate an absent folder — a destination that does not exist yet — must check for it
    /// and substitute an empty dictionary themselves, which <see cref="ScanPair"/> does.
    /// </exception>
    public static Dictionary<string, FileState> Scan(
        string rootPath,
        FolderPair pair,
        Action? onFileScanned = null,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Folder not found: '{rootPath}'.");

        foreach (var fullPath in EnumerateFiles(rootPath, pair, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (fullPath.EndsWith(TempFileSuffix, StringComparison.OrdinalIgnoreCase))
                continue;

            var relativePath = Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/');

            if (IsExcluded(relativePath, pair.ExcludePatterns))
                continue;

            var info = new FileInfo(fullPath);
            result[relativePath] = new FileState
            {
                RelativePath = relativePath,
                SizeBytes = info.Length,
                LastWriteTimeUtc = info.LastWriteTimeUtc
            };

            onFileScanned?.Invoke();
        }

        return result;
    }

    /// <summary>
    /// Scans both sides of <paramref name="pair"/>. Use this rather than calling
    /// <see cref="Scan"/> twice: it enforces which sides have to actually be present before
    /// a plan is built from them.
    /// </summary>
    /// <remarks>
    /// A missing folder must not be treated as an empty one. An empty side means "every file
    /// that was here is gone", and Echo replays a deletion on the left as a deletion on the
    /// right — so running a pair whose left side merely failed to mount would delete the whole
    /// right-hand copy. Which sides must exist therefore follows the mode:
    /// <list type="bullet">
    /// <item><b>Echo</b> and <b>Contribute</b> derive the plan from the left alone, so the left
    /// must exist. The right is a destination and may legitimately not exist yet — a pair that
    /// has never been run — in which case it scans as empty and everything is copied into it.</item>
    /// <item><b>Sync</b> derives the plan from both sides, so both must exist; a side that is
    /// absent rather than empty would propagate deletions the user never made.</item>
    /// </list>
    /// An absent destination is accepted only when the volume it sits on is reachable,
    /// otherwise an unmounted drive would be recreated file by file somewhere unintended.
    /// A folder that exists but is empty is left alone to mean what it says: its files really
    /// were deleted, and that deletion should propagate.
    /// </remarks>
    /// <exception cref="PairNotReadyException">If a folder this pair's mode requires is unavailable.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancellationToken"/> fires mid-scan.</exception>
    public static (Dictionary<string, FileState> Left, Dictionary<string, FileState> Right) ScanPair(
        FolderPair pair,
        Action? onFileScanned = null,
        CancellationToken cancellationToken = default)
    {
        RequirePresent(pair, pair.LeftPath, "left");

        if (pair.Mode == SyncMode.Sync)
            RequirePresent(pair, pair.RightPath, "right");
        else if (!Directory.Exists(pair.RightPath))
            RequireVolume(pair, pair.RightPath, "right");

        var left = Scan(pair.LeftPath, pair, onFileScanned, cancellationToken);

        // Echo/Contribute with a destination that does not exist yet: confirmed creatable
        // above, so an empty right is the truth rather than a guess, and every file on the
        // left is "new on right" and gets copied in.
        var right = Directory.Exists(pair.RightPath)
            ? Scan(pair.RightPath, pair, onFileScanned, cancellationToken)
            : new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);

        return (left, right);
    }

    private static void RequirePresent(FolderPair pair, string path, string side)
    {
        if (!Directory.Exists(path))
            throw new PairNotReadyException(pair.Name, path, side, !VolumeExists(path));
    }

    private static void RequireVolume(FolderPair pair, string path, string side)
    {
        if (!VolumeExists(path))
            throw new PairNotReadyException(pair.Name, path, side, volumeMissing: true);
    }

    /// <summary>
    /// True if the drive or share a path sits on is reachable, which separates "the folder was
    /// deleted or renamed" from "the disk isn't there" — different causes, different fixes.
    /// </summary>
    private static bool VolumeExists(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            // A relative path has no root to check; don't claim the volume is missing.
            return string.IsNullOrEmpty(root) || Directory.Exists(root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A path malformed enough that it has no resolvable root isn't a missing volume.
            return true;
        }
    }

    /// <summary>
    /// Walks <paramref name="rootPath"/> depth-first, skipping excluded folders rather than
    /// descending into them and discarding the contents afterwards. For a tree carrying a
    /// node_modules or a .git that is the difference between touching every file in it on
    /// every scan and never opening it at all.
    ///
    /// Errors are deliberately *not* swallowed. An unreadable folder has to fail the scan,
    /// because a file missing from a scan is indistinguishable from a file that was deleted —
    /// and in Echo mode a delete on the left is replayed as a delete on the right. Skipping
    /// quietly would turn "I can't read this folder" into "delete the backup of it".
    /// </summary>
    private static IEnumerable<string> EnumerateFiles(
        string rootPath,
        FolderPair pair,
        CancellationToken cancellationToken)
    {
        // These options reproduce what Directory.EnumerateFiles(path, "*", SearchOption) uses,
        // so the set of files found is unchanged from before pruning was added: hidden and
        // system files are still included (AttributesToSkip = 0), and an unreadable folder
        // still throws rather than being skipped (IgnoreInaccessible = false). That last one
        // matters more than it looks — see the remarks above.
        var options = new EnumerationOptions
        {
            // Always. A pair used to be able to opt out of subfolders, which made a
            // folder-sync tool that syncs one folder and ignores everything inside it —
            // and the only way to turn it back on was the GUI checkbox, so a pair created
            // that way from the CLI could silently sync a fraction of its files.
            RecurseSubdirectories = true,
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
            MatchType = MatchType.Win32
        };

        var enumerable = new FileSystemEnumerable<string>(
            rootPath,
            (ref FileSystemEntry entry) => entry.ToFullPath(),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,

            // The whole point of the exercise: an excluded folder is never descended into,
            // so its contents cost nothing. One pass, same as a plain recursive enumeration.
            //
            // Junctions and directory symlinks are not descended into at all. Two reasons,
            // and the first is the serious one:
            //
            //   * A link pointing at one of its own ancestors is a cycle, and nothing else
            //     here would stop it. The walk would descend forever, and in Echo mode it
            //     would be writing an ever-deepening nest of duplicates to the other side
            //     the whole time, until some path finally grew past the limit and the run
            //     died halfway through.
            //   * Even without a cycle, a link is a door out of the tree the user chose.
            //     Someone syncing D:\Music has no reason to expect a junction in there to
            //     drag in forty gigabytes from another drive as real files.
            //
            // The link test comes first because for all but a handful of folders it is a
            // single bit, where IsExcluded builds a relative path and walks the pattern list.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !IsLinkOutOfTree(entry.ToFullPath(), entry.Attributes) &&
                !IsExcluded(
                    Path.GetRelativePath(rootPath, entry.ToFullPath()).Replace('\\', '/'),
                    pair.ExcludePatterns)
        };

        foreach (var fullPath in enumerable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return fullPath;
        }
    }

    /// <summary>
    /// Whether a directory is a junction or symlink, i.e. a name standing in for somewhere
    /// else that the walk should not follow.
    /// </summary>
    /// <remarks>
    /// The reparse-point attribute alone is not the test. Plenty of things that are not
    /// links use one: OneDrive Files On-Demand placeholders, deduplicated volumes,
    /// WIM-backed files. Treating those as links would hide their contents from the scan,
    /// and a file missing from a scan reads as a deleted file, which Echo replays as a
    /// delete on the other side — so the failure mode is a backup being erased, not a
    /// folder being skipped.
    ///
    /// Whether the attribute is even visible varies. Measured on a synced OneDrive tree
    /// here, the cloud filter masks it: PowerShell reports Directory+ReparsePoint on
    /// those folders while .NET sees plain Directory, so an attribute-only test happens
    /// to behave on this machine. That is not something to rely on — it depends on the
    /// process, the provider and the Windows build.
    ///
    /// LinkTarget draws the line in the right place regardless: it is non-null only for
    /// the name-surrogate reparse points — junctions and symlinks — and null for every
    /// other tag type. It costs a stat, but only for a directory that shows the attribute
    /// at all, which is rare and on a masked tree is none of them.
    ///
    /// Files are deliberately not filtered this way. A placeholder file has the attribute
    /// as well, and those are ordinary files that must keep being synced.
    /// </remarks>
    private static bool IsLinkOutOfTree(string fullPath, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0)
            return false;

        try
        {
            return new DirectoryInfo(fullPath).LinkTarget is not null;
        }
        catch (IOException)
        {
            // Unreadable for some other reason: let the walk try it and fail loudly there
            // rather than silently dropping a folder here.
            return false;
        }
    }

    /// <summary>
    /// Computes and caches the SHA-256 hash for a file, given its relative path under root.
    /// Call only when a definitive comparison is needed (e.g. resolving a Sync conflict) —
    /// hashing every file on every run does not scale to large trees.
    /// </summary>
    public static string ComputeHash(string rootPath, string relativePath)
    {
        var fullPath = Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        using var stream = File.OpenRead(fullPath);
        using var sha256 = SHA256.Create();
        var hashBytes = sha256.ComputeHash(stream);
        return Convert.ToHexString(hashBytes);
    }

    /// <summary>
    /// True if the file at <paramref name="relativePath"/> genuinely differs in content
    /// between <paramref name="leftRoot"/> and <paramref name="rightRoot"/>, verified by hash
    /// rather than size/timestamp. Used to confirm real Sync conflicts instead of trusting
    /// the quick size+timestamp check, which can be fooled by coincidental matches/mismatches.
    /// </summary>
    public static bool FilesDiffer(string leftRoot, string rightRoot, string relativePath)
    {
        var leftHash = ComputeHash(leftRoot, relativePath);
        var rightHash = ComputeHash(rightRoot, relativePath);
        return !string.Equals(leftHash, rightHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True if <paramref name="relativePath"/> — a path relative to the scan root, using '/'
    /// separators — is excluded by any of <paramref name="patterns"/>.
    ///
    /// Patterns use <c>*</c> and <c>?</c> wildcards and match case-insensitively, as Windows
    /// paths do. A pattern is read one of two ways:
    /// <list type="bullet">
    /// <item><description>
    /// <b>No '/' in it</b> ("*.tmp", "Thumbs.db", "node_modules") — matched against the file's
    /// own name, and against every folder name on its path. So a bare folder name excludes
    /// that folder's entire contents, wherever in the tree it appears.
    /// </description></item>
    /// <item><description>
    /// <b>Contains a '/'</b> ("bin/Debug", "*/obj") — anchored at the scan root, and matched
    /// against the whole relative path as well as everything beneath it. "bin/Debug" therefore
    /// excludes the root's bin\Debug but not src\bin\Debug.
    /// </description></item>
    /// </list>
    /// Backslashes are accepted interchangeably with '/', and a trailing "/" or "/*" means the
    /// same as the bare path — "node_modules", "node_modules\" and "node_modules/*" are one
    /// and the same pattern. Note that <c>*</c> spans separators, so "*/obj" matches obj at any
    /// depth below the root.
    /// </summary>
    public static bool IsExcluded(string relativePath, IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0)
            return false;

        var fileName = Path.GetFileName(relativePath);

        foreach (var rawPattern in patterns)
        {
            var pattern = NormalisePattern(rawPattern);
            if (pattern.Length == 0)
                continue;

            if (pattern.Contains('/'))
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, relativePath)
                    || FileSystemName.MatchesSimpleExpression(pattern + "/*", relativePath))
                    return true;
            }
            else
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, fileName)
                    || MatchesFolderOnPath(pattern, relativePath))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Puts a user-written pattern into the one form <see cref="IsExcluded"/> matches against:
    /// '/' separators, no surrounding whitespace, and no trailing "/" or "/*" — both of which
    /// people write to mean "this folder's contents" and which the folder rule already covers.
    /// </summary>
    private static string NormalisePattern(string pattern)
    {
        var normalised = pattern.Trim().Replace('\\', '/');

        if (normalised.EndsWith("/*", StringComparison.Ordinal))
            normalised = normalised[..^2];

        return normalised.Trim('/');
    }

    /// <summary>
    /// True if any folder on <paramref name="relativePath"/> matches <paramref name="pattern"/>.
    /// The file's own name is not considered — <see cref="IsExcluded"/> tests that separately.
    /// </summary>
    private static bool MatchesFolderOnPath(string pattern, string relativePath)
    {
        var lastSeparator = relativePath.LastIndexOf('/');
        if (lastSeparator < 0)
            return false;

        foreach (var folder in relativePath[..lastSeparator].Split('/'))
        {
            if (folder.Length > 0 && FileSystemName.MatchesSimpleExpression(pattern, folder))
                return true;
        }

        return false;
    }
}

/// <summary>
/// Thrown when a pair can't be scanned because a folder its mode depends on is unavailable.
/// Carries which side and why, so a caller can say what to reconnect or fix rather than
/// surfacing a bare I/O error — and so the user knows nothing was changed.
/// </summary>
public sealed class PairNotReadyException : Exception
{
    public PairNotReadyException(string pairName, string folderPath, string side, bool volumeMissing)
        : base(BuildMessage(pairName, folderPath, side, volumeMissing))
    {
        PairName = pairName;
        FolderPath = folderPath;
        Side = side;
        VolumeMissing = volumeMissing;
    }

    public string PairName { get; }

    public string FolderPath { get; }

    /// <summary>"left" or "right".</summary>
    public string Side { get; }

    /// <summary>True when the drive or share itself is unreachable, not just the folder.</summary>
    public bool VolumeMissing { get; }

    private static string BuildMessage(string pairName, string folderPath, string side, bool volumeMissing)
    {
        var cause = volumeMissing
            ? "the drive or share it lives on isn't available"
            : "it doesn't exist";

        return $"Pair '{pairName}': can't read the {side} folder '{folderPath}' — {cause}. "
             + "Nothing was scanned and nothing was changed. A missing folder isn't the same as "
             + "an empty one: carrying on would read every file on the other side as deleted and "
             + "plan to remove it. Reconnect the drive or fix the path, then run again.";
    }
}
