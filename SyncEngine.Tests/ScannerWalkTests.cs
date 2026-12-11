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
    private readonly List<string> _junctions = [];

    public ScannerWalkTests()
    {
        _root = Directory.CreateTempSubdirectory("foldersync-walk-").FullName;
    }

    public void Dispose()
    {
        // Junctions come out first, one at a time and without recursing. A recursive
        // delete that meets a reparse point throws "The parameter is incorrect" on some
        // machines — it does on the CI runner and does not here — which fails a test in
        // teardown after its assertion has already passed. Deleting the link itself is
        // also the only safe order: it removes the name, never what is behind it.
        foreach (var junction in _junctions)
        {
            try
            {
                Directory.Delete(junction);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (UnauthorizedAccessException)
        {
            // A test that denies itself access to a folder restores it in its own finally;
            // if that ever fails, leaving a temp folder behind beats failing the run here.
        }
        catch (IOException)
        {
            // Likewise: a leftover temp folder is not worth failing a passing run over.
        }
    }

    [Fact]
    public void Scan_ReturnsFilesAtEveryDepth()
    {
        Write("a.txt");
        Write("one/b.txt");
        Write("one/two/three/c.txt");

        Assert.Equal(
            ["a.txt", "one/b.txt", "one/two/three/c.txt"],
            Scan(Pair()).Keys.OrderBy(k => k).ToArray());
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
            Assert.Equal(["a.txt"], Scan(Pair("node_modules")).Keys.ToArray());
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

    /// <summary>
    /// A junction pointing at one of its own ancestors is a cycle. Before reparse points
    /// were skipped nothing here broke it, so this test would not have failed — it would
    /// have run until a path grew past the limit, which is exactly the point: the damage
    /// in Echo mode is done on the way, as a deepening nest of copies on the other side.
    /// The assertion is just that the scan terminates and sees only the real file.
    /// </summary>
    [Fact]
    public void Scan_DoesNotRecurseThroughAJunctionToItsOwnAncestor()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Write("a.txt");
        if (!TryCreateJunction("loop", _root))
            return;

        Assert.Equal(["a.txt"], Scan(Pair()).Keys.ToArray());
    }

    /// <summary>
    /// The non-cyclic half: a junction is a door out of the tree the user picked, and what
    /// is behind it is not theirs to copy. Pinned separately because it is the case a
    /// cycle check alone would let through.
    /// </summary>
    [Fact]
    public void Scan_DoesNotFollowAJunctionOutOfTheTree()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var outside = Directory.CreateTempSubdirectory("foldersync-outside-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(outside, "elsewhere.txt"), "x");

            Write("a.txt");
            if (!TryCreateJunction("linked", outside))
                return;

            Assert.Equal(["a.txt"], Scan(Pair()).Keys.ToArray());
        }
        finally
        {
            try { Directory.Delete(outside, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Creates a directory junction, which unlike a symlink needs no elevation. Returns
    /// false rather than failing if the filesystem won't take one, so the suite still runs
    /// somewhere that can't make them.
    /// </summary>
    private bool TryCreateJunction(string linkRelativePath, string targetFullPath)
    {
        var link = Path.Combine(_root, linkRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);

        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{targetFullPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });

        if (proc is null)
            return false;

        proc.WaitForExit();

        if (proc.ExitCode != 0 || !Directory.Exists(link))
            return false;

        _junctions.Add(link);
        return true;
    }

    private Dictionary<string, FileState> Scan(FolderPair pair) => Scanner.Scan(_root, pair);

    private FolderPair Pair(params string[] excludes) => new()
    {
        Name = "test",
        LeftPath = _root,
        RightPath = "R",
        Mode = SyncMode.Echo,
        ExcludePatterns = [.. excludes]
    };

    private void Write(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "x");
    }
}
