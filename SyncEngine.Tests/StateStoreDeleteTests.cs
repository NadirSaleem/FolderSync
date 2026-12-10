using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Deleting a pair has to take its snapshot with it. Snapshots reach tens of megabytes on a
/// large pair, and nothing else ever removes one: before this existed, every pair ever
/// deleted left its history on disk forever under a name nothing referred to any more.
///
/// The counterpart risk is deleting one that is still wanted. Losing a snapshot makes the
/// next run a first run, which cannot tell a deletion from a file that never existed — so a
/// file deleted on one side gets copied back from the other instead of being removed. That
/// is why this is driven only by an explicit removal, and never by sweeping for snapshots
/// with no matching pair.
/// </summary>
public class StateStoreDeleteTests : IDisposable
{
    private readonly string _stateDir;
    private readonly StateStore _store;

    public StateStoreDeleteTests()
    {
        _stateDir = Directory.CreateTempSubdirectory("foldersync-delete-").FullName;
        _store = new StateStore(_stateDir);
    }

    public void Dispose() => Directory.Delete(_stateDir, recursive: true);

    [Fact]
    public void Delete_RemovesTheSnapshotFromDisk()
    {
        _store.Save("Temp", Snapshot("junk.bin"));
        Assert.Single(Directory.GetFiles(_stateDir));

        _store.Delete("Temp");

        Assert.Empty(Directory.GetFiles(_stateDir));
        Assert.Null(_store.GetLastRunUtc("Temp"));
    }

    [Fact]
    public void Delete_LeavesOtherPairsAlone()
    {
        _store.Save("Keep", Snapshot("keep.txt"));
        _store.Save("Drop", Snapshot("drop.txt"));

        _store.Delete("Drop");

        Assert.Contains("keep.txt", _store.Load("Keep").Left.Keys);
        Assert.Null(_store.GetLastRunUtc("Drop"));
    }

    [Fact]
    public void Delete_WithNoSavedState_IsANoOp()
    {
        // A pair removed before it was ever run has no snapshot. That is not an error.
        _store.Delete("Never run");

        Assert.Empty(Directory.GetFiles(_stateDir));
    }

    [Fact]
    public void Delete_MatchesTheNameSaveUsed_IncludingCharactersIllegalInAFilename()
    {
        // Save sanitises the name into a filename; Delete has to sanitise it identically or
        // it looks for a file that was never written and silently leaves the real one behind.
        const string awkward = "Backup: D:/work > Z:";
        _store.Save(awkward, Snapshot("a.txt"));
        Assert.Single(Directory.GetFiles(_stateDir));

        _store.Delete(awkward);

        Assert.Empty(Directory.GetFiles(_stateDir));
    }

    [Fact]
    public void Delete_IsCaseInsensitiveLikeTheFilesystem()
    {
        _store.Save("Music", Snapshot("song.mp3"));

        _store.Delete("music");

        Assert.Empty(Directory.GetFiles(_stateDir));
    }

    [Fact]
    public void Delete_ThenSave_StartsFromAnEmptySnapshot()
    {
        _store.Save("Pair", Snapshot("old.txt"));
        _store.Delete("Pair");

        Assert.Empty(_store.Load("Pair").Left);
    }

    private static PairSnapshot Snapshot(string file) => new()
    {
        Left = { [file] = new FileState { RelativePath = file, SizeBytes = 1, LastWriteTimeUtc = DateTime.UtcNow } },
        LastRunUtc = DateTime.UtcNow
    };
}
