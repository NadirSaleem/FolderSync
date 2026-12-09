using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// A snapshot that can't be read must fail loudly and say what to do about it. Quietly
/// returning an empty snapshot instead would turn the run into a first run, and a first run
/// can't detect deletions — a file deleted on one side would be copied back from the other
/// rather than removed.
/// </summary>
public class StateStoreLoadTests : IDisposable
{
    private readonly string _stateDir;
    private readonly StateStore _store;

    public StateStoreLoadTests()
    {
        _stateDir = Directory.CreateTempSubdirectory("foldersync-load-").FullName;
        _store = new StateStore(_stateDir);
    }

    public void Dispose() => Directory.Delete(_stateDir, recursive: true);

    [Fact]
    public void Load_WithNoSnapshot_ReturnsAnEmptyOne()
    {
        var loaded = _store.Load("Never run");

        Assert.Empty(loaded.Left);
        Assert.Empty(loaded.Right);
    }

    [Theory]
    [InlineData("", "empty file — the classic truncation artefact")]
    [InlineData("{ \"Left\": {", "cut off part way through")]
    [InlineData("not json at all", "replaced by something else entirely")]
    [InlineData("\0\0\0\0", "nul bytes, as a half-written file can leave")]
    public void Load_WithADamagedSnapshot_ThrowsSomethingActionable(string contents, string why)
    {
        File.WriteAllText(Path.Combine(_stateDir, "Pair.json"), contents);

        var ex = Assert.Throws<CorruptSnapshotException>(() => _store.Load("Pair"));

        Assert.Equal("Pair", ex.PairName);
        // The message has to name the file, because deleting it is the way out.
        Assert.Contains(Path.Combine(_stateDir, "Pair.json"), ex.Message);
        Assert.Contains("Pair", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.True(why.Length > 0);
    }

    [Fact]
    public void Load_WithADamagedSnapshot_DoesNotDeleteIt()
    {
        // Recovery is the user's call: the file is evidence until they say otherwise.
        var path = Path.Combine(_stateDir, "Pair.json");
        File.WriteAllText(path, "{ truncated");

        Assert.Throws<CorruptSnapshotException>(() => _store.Load("Pair"));

        Assert.True(File.Exists(path));
        Assert.Equal("{ truncated", File.ReadAllText(path));
    }

    [Fact]
    public void Load_AfterTheDamagedSnapshotIsDeleted_StartsClean()
    {
        var path = Path.Combine(_stateDir, "Pair.json");
        File.WriteAllText(path, "{ truncated");
        Assert.Throws<CorruptSnapshotException>(() => _store.Load("Pair"));

        File.Delete(path);

        Assert.Empty(_store.Load("Pair").Left);
    }

    [Fact]
    public void Load_WithAJsonNullSnapshot_ReturnsAnEmptyOne()
    {
        // "null" parses cleanly but deserializes to nothing — not damage, so not an error.
        File.WriteAllText(Path.Combine(_stateDir, "Pair.json"), "null");

        Assert.Empty(_store.Load("Pair").Left);
    }

    [Fact]
    public void Load_ReadsBackWhatSaveWrote()
    {
        var snapshot = new PairSnapshot { LastRunUtc = DateTime.UtcNow };
        snapshot.Left["a.txt"] = new FileState
        {
            RelativePath = "a.txt", SizeBytes = 7, LastWriteTimeUtc = DateTime.UtcNow
        };
        _store.Save("Pair", snapshot);

        Assert.Equal(7, _store.Load("Pair").Left["a.txt"].SizeBytes);
    }
}
