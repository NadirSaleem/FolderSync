using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Covers how Scanner walks the tree, as opposed to which paths it keeps
/// (ScannerExcludeTests). The distinction matters because "excluded" used to mean
/// "enumerated, then thrown away" — these tests pin down that an excluded folder is
/// genuinely never opened, and that an unreadable one still fails the scan loudly.
/// </summary>
public class ScannerWalkTests : IDisposable
{
    private readonly string _root;

    public ScannerWalkTests()
    {
        _root = Directory.CreateTempSubdirectory("foldersync-walk-").FullName;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (UnauthorizedAccessException)
        {
            // A test that denies itself access to a folder restores it in its own finally;
            // if that ever fails, leaving a temp folder behind beats failing the run here.
        }
    }

    [Fact]
    public void Scan_Recursive_ReturnsFilesAtEveryDepth()
    {
        Write("a.txt");
        Write("one/b.txt");
        Write("one/two/three/c.txt");

        Assert.Equal(
            ["a.txt", "one/b.txt", "one/two/three/c.txt"],
            Scan(Pair()).Keys.OrderBy(k => k).ToArray());
    }

    [Fact]
    public void Scan_NonRecursive_ReturnsOnlyTheTopFolder()
    {
        Write("a.txt");
        Write("b.txt");
        Write("sub/c.txt");
        Write("sub/deeper/d.txt");

        Assert.Equal(
            ["a.txt", "b.txt"],
            Scan(Pair(recursive: false)).Keys.OrderBy(k => k).ToArray());
    }

    [Fact]
    public void Scan_NonRecursive_IsUnaffectedByFolderExcludes()
    {
        Write("a.txt");
        Write("sub/b.txt");

        // Nothing below the top folder is scanned anyway, so an exclude changes nothing.
        Assert.Equal(["a.txt"], Scan(Pair(recursive: false, "sub")).Keys.ToArray());
    }

    [Fact]
    public void Scan_SkipsInProgressTempCopies()
    {
        Write("a.txt");
        Write("b.txt" + Scanner.TempFileSuffix);
        Write("sub/c.txt" + Scanner.TempFileSuffix);

        Assert.Equal(["a.txt"], Scan(Pair()).Keys.ToArray());
    }

    /// <summary>
    /// The one test that can tell pruning from filtering. The excluded folder is made
    /// genuinely unreadable, so a scan that walks into it *must* throw — proving that the
    /// scan which succeeds never opened it, rather than opening it and discarding the result.
    /// </summary>
    [Fact]
    public void Scan_DoesNotOpenExcludedFolders()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Write("a.txt");
        Write("node_modules/inside.js");

        var blocked = new DirectoryInfo(Path.Combine(_root, "node_modules"));
        var security = blocked.GetAccessControl();
        var denyRead = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory | FileSystemRights.ReadData,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Deny);

        security.AddAccessRule(denyRead);
        blocked.SetAccessControl(security);

        try
        {
            // Not excluded: the walk goes in, and can't read it.
            Assert.Throws<UnauthorizedAccessException>(() => Scan(Pair()));

            // Excluded: never opened, so the scan completes and returns the rest.
            Assert.Equal(["a.txt"], Scan(Pair(recursive: true, "node_modules")).Keys.ToArray());
        }
        finally
        {
            security.RemoveAccessRule(denyRead);
            blocked.SetAccessControl(security);
        }
    }

    /// <summary>
    /// A folder that can't be read has to fail the scan rather than be skipped quietly: a
    /// file missing from a scan reads as a deleted file, and Echo mode replays a delete on
    /// the left as a delete on the right.
    /// </summary>
    [Fact]
    public void Scan_FailsLoudlyOnAnUnreadableFolder()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Write("a.txt");
        Write("locked/b.txt");

        var blocked = new DirectoryInfo(Path.Combine(_root, "locked"));
        var security = blocked.GetAccessControl();
        var denyRead = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory | FileSystemRights.ReadData,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Deny);

        security.AddAccessRule(denyRead);
        blocked.SetAccessControl(security);

        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Scan(Pair()));
        }
        finally
        {
            security.RemoveAccessRule(denyRead);
            blocked.SetAccessControl(security);
        }
    }

    /// <summary>
    /// This used to assert the opposite — that a missing root scanned as empty. That was the
    /// bug: an empty scan means "every file here is gone", which Echo replays as deletions on
    /// the other side, so a pair whose left side failed to mount planned to delete the whole
    /// right-hand copy. A folder that isn't there has to fail, not return nothing.
    /// </summary>
    [Fact]
    public void Scan_MissingRoot_ThrowsRatherThanScanningAsEmpty()
    {
        var missing = Path.Combine(_root, "not-there");

        var ex = Assert.Throws<DirectoryNotFoundException>(() => Scanner.Scan(missing, Pair()));
        Assert.Contains(missing, ex.Message);
    }

    private Dictionary<string, FileState> Scan(FolderPair pair) => Scanner.Scan(_root, pair);

    private FolderPair Pair(bool recursive = true, params string[] excludes) => new()
    {
        Name = "test",
        LeftPath = _root,
        RightPath = "R",
        Mode = SyncMode.Echo,
        ExcludePatterns = [.. excludes],
        Recursive = recursive
    };

    private void Write(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "x");
    }
}
