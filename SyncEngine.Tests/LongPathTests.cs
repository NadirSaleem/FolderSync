using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Pins support for paths past MAX_PATH (260 characters).
///
/// Nothing in the engine does anything special to get this: System.IO converts to the \\?\
/// extended form internally, so a deep path already scanned, copied and hashed correctly
/// before these tests existed — measured at 440 characters. They are here because that
/// support is implicit, and implicit behaviour regresses silently. A future change that
/// introduces its own path handling, a Win32 P/Invoke, or a string-length check would break
/// deep trees with no other warning, and the trees it would break are real: the longest path
/// in the author's own media folders sits at 257 characters, three short of the limit.
///
/// These need the OS-wide LongPathsEnabled setting. Where it's off, creating the fixture
/// fails and the test returns rather than reporting a failure it can't do anything about —
/// xUnit 2.x has no dynamic skip.
/// </summary>
public class LongPathTests : IDisposable
{
    private readonly string _root;

    public LongPathTests()
    {
        _root = Directory.CreateTempSubdirectory("fs-lp-").FullName;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException)
        {
            // A deep tree that won't delete is the OS's business, not this test run's.
        }
    }

    [Fact]
    public void Scan_FindsAFileWhosePathExceedsMaxPath()
    {
        var left = DeepDir("L", out var depth);
        if (left is null)
            return;

        var relative = Path.Combine(Enumerable.Repeat(Segment, depth).ToArray()).Replace('\\', '/');
        WriteDeep(left, "deep.txt");

        var scanned = Scanner.Scan(Path.Combine(_root, "L"), Pair(SyncMode.Echo, "L", "R"));

        var key = Assert.Single(scanned.Keys);
        Assert.Equal($"{relative}/deep.txt", key);
        Assert.True(Path.Combine(left, "deep.txt").Length > 260,
            "fixture should exceed MAX_PATH or this test proves nothing");
    }

    [Fact]
    public void Copy_WritesToAPathExceedingMaxPath()
    {
        var left = DeepDir("L", out _);
        if (left is null)
            return;

        WriteDeep(left, "deep.txt");
        Directory.CreateDirectory(Path.Combine(_root, "R"));

        var pair = Pair(SyncMode.Echo, "L", "R");
        var (scannedLeft, scannedRight) = Scanner.ScanPair(pair);
        var plan = DiffEngine.BuildPlan(pair, scannedLeft, scannedRight, TestData.Snapshot());

        var action = Assert.Single(plan);
        Assert.Equal(ActionType.CopyLeftToRight, action.Type);

        var result = ActionExecutor.Apply(pair, plan);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Applied);

        // The copy landed, at full depth, with the right bytes.
        var copied = Scanner.Scan(Path.Combine(_root, "R"), pair);
        Assert.Single(copied);
        var destination = Path.Combine(Path.Combine(_root, "R"), action.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(destination.Length > 260);
        Assert.Equal(Payload, File.ReadAllText(destination));
    }

    [Fact]
    public void Hash_ReadsAFileWhosePathExceedsMaxPath()
    {
        // Conflict detection in Sync mode hashes both copies, which is a second read path
        // through the file system and so a second place a length limit could bite.
        var left = DeepDir("L", out _);
        if (left is null)
            return;

        WriteDeep(left, "deep.txt");
        var pair = Pair(SyncMode.Echo, "L", "R");
        var relativePath = Scanner.Scan(Path.Combine(_root, "L"), pair).Keys.Single();

        // Without this the test would pass on a machine that couldn't build the deep fixture
        // at all, proving nothing about long paths.
        Assert.True(Path.Combine(left, "deep.txt").Length > 260,
            "fixture should exceed MAX_PATH or this test proves nothing");

        var hash = Scanner.ComputeHash(Path.Combine(_root, "L"), relativePath);

        Assert.False(string.IsNullOrWhiteSpace(hash));
        Assert.Equal(64, hash.Length); // SHA-256, hex
    }

    // ---- fixture ------------------------------------------------------------------------

    private const string Segment = "a-folder-name-of-some-length";
    private const string Payload = "long path payload";

    /// <summary>
    /// Creates a directory under <paramref name="side"/> deep enough that a file inside it
    /// exceeds 260 characters. Null if this machine won't allow it.
    /// </summary>
    private string? DeepDir(string side, out int depth)
    {
        var path = Path.Combine(_root, side);
        depth = 0;

        while (path.Length < 250)
        {
            path = Path.Combine(path, Segment);
            depth++;
        }

        try
        {
            Directory.CreateDirectory(path);
            return path;
        }
        catch (Exception ex) when (ex is PathTooLongException or DirectoryNotFoundException or IOException)
        {
            return null; // Long paths unavailable on this machine.
        }
    }

    private static void WriteDeep(string dir, string name) =>
        File.WriteAllText(Path.Combine(dir, name), Payload);

    private FolderPair Pair(SyncMode mode, string left, string right) => new()
    {
        Name = "longpath",
        LeftPath = Path.Combine(_root, left),
        RightPath = Path.Combine(_root, right),
        Mode = mode
    };
}

