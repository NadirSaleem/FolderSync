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
    public static Dictionary<string, FileState> Scan(
        string rootPath,
        FolderPair pair,
        Action? onFileScanned = null,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(rootPath))
            return result;

        var searchOption = pair.Recursive
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;

        foreach (var fullPath in Directory.EnumerateFiles(rootPath, "*", searchOption))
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
