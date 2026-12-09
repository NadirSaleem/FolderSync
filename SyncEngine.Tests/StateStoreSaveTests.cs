using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// A snapshot is written by swapping a complete file into place, never over the live one.
/// A half-written snapshot is worse than none: Load throws, and clearing it to recover makes
/// the next run a "first run", which can't tell a deletion from a file that never existed.
/// </summary>
public class StateStoreSaveTests : IDisposable
{
    private readonly string _stateDir;
    private readonly StateStore _store;

    public StateStoreSaveTests()
    {
        _stateDir = Directory.CreateTempSubdirectory("foldersync-save-").FullName;
        _store = new StateStore(_stateDir);
    }

    public void Dispose() => Directory.Delete(_stateDir, recursive: true);

    [Fact]
    public void Save_ThenLoad_RoundTripsBothSides()
    {
        var snapshot = Snapshot("left.txt");
        snapshot.Right["right.txt"] = State("right.txt");

        _store.Save("Pair", snapshot);

        var loaded = _store.Load("Pair");
        Assert.Contains("left.txt", loaded.Left.Keys);
        Assert.Contains("right.txt", loaded.Right.Keys);
    }

    [Fact]
    public void Save_LeavesNoTempFileBehind()
    {
        _store.Save("Pair", Snapshot("a.txt"));

        Assert.Empty(Directory.GetFiles(_stateDir, "*" + Scanner.TempFileSuffix));
        Assert.Single(Directory.GetFiles(_stateDir));
    }


    [Fact]
    public void Save_LeavesPreviousSnapshotReadable_WhenTheSwapFails()
    {
        _store.Save("Pair", Snapshot("original.txt"));
        var path = Path.Combine(_stateDir, "Pair.json");

        // Hold the live snapshot open so the rename can't replace it — standing in for a
        // crash or power cut arriving before the swap. The point is what survives: the
        // previous snapshot, intact and loadable, rather than a truncated one.
        using (var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Which exception the OS raises for a blocked rename is its business; what matters
            // is that the failure surfaces rather than being swallowed.
            Assert.ThrowsAny<Exception>(() => _store.Save("Pair", Snapshot("replacement.txt")));
        }

        Assert.Equal(["original.txt"], _store.Load("Pair").Left.Keys.ToArray());
        Assert.Empty(Directory.GetFiles(_stateDir, "*" + Scanner.TempFileSuffix));
    }

    [Fact]
    public void Save_IsNotDisturbedByALeftoverTempFile()
    {
        // A temp file from an earlier interrupted save must not block the next one.
        File.WriteAllText(Path.Combine(_stateDir, "Pair.json" + Scanner.TempFileSuffix), "{ truncated");

        _store.Save("Pair", Snapshot("a.txt"));

        Assert.Contains("a.txt", _store.Load("Pair").Left.Keys);
        Assert.Empty(Directory.GetFiles(_stateDir, "*" + Scanner.TempFileSuffix));
    }

    /// <summary>
    /// The one test here that fails if Save goes back to writing over the live snapshot —
    /// the others still pass against that version, because an in-place write that runs to
    /// completion looks identical from the outside.
    ///
    /// Crash-safety itself can't be provoked in-process, so this asserts the mechanism that
    /// provides it: after a save, a *different* file occupies the path. Writing in place
    /// keeps the same file and so keeps the same NTFS file id; swapping a finished file in
    /// replaces it with another. That difference is the whole guarantee — an interrupted
    /// save damages only the temp file, and the live snapshot is replaced in one step or
    /// not at all.
    /// </summary>
    [Fact]
    public void Save_SwapsInANewFile_RatherThanWritingOverTheLiveOne()
    {
        if (!OperatingSystem.IsWindows()) return;

        _store.Save("Pair", Snapshot("first.txt"));
        var path = Path.Combine(_stateDir, "Pair.json");
        var before = FileId(path);

        _store.Save("Pair", Snapshot("second.txt"));

        Assert.NotEqual(before, FileId(path));
        Assert.Equal(["second.txt"], _store.Load("Pair").Left.Keys.ToArray());
    }

    /// <summary>The NTFS id identifying the file itself, not the name pointing at it.</summary>
    private static (uint Volume, uint High, uint Low) FileId(string path)
    {
        using var handle = File.OpenHandle(path);
        if (!GetFileInformationByHandle(handle, out var info))
            throw new IOException($"could not read file information for '{path}'");
        return (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle handle, out ByHandleFileInformation info);

    [Fact]
    public async Task Save_WaitsOutAHolderThatReleasesTheSnapshot()
    {
        _store.Save("Pair", Snapshot("original.txt"));
        var path = Path.Combine(_stateDir, "Pair.json");

        // Stands in for a scanner or indexer with the snapshot briefly open. The swap cannot
        // replace a file while it is held, so the save has to wait rather than give up —
        // writing in place used to survive this, and the fix must not lose that.
        var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var released = Task.Run(async () => { await Task.Delay(75); holder.Dispose(); });

        _store.Save("Pair", Snapshot("replacement.txt"));
        await released;

        Assert.Equal(["replacement.txt"], _store.Load("Pair").Left.Keys.ToArray());
    }

    private static PairSnapshot Snapshot(string file) => new()
    {
        Left = { [file] = State(file) },
        LastRunUtc = DateTime.UtcNow
    };

    private static FileState State(string file) =>
        new() { RelativePath = file, SizeBytes = 1, LastWriteTimeUtc = DateTime.UtcNow };
}
