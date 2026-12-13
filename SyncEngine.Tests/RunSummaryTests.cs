using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// The record of what a pair's last run did. The plan list marks each file a run could not
/// apply, but the next Preview clears those marks and closing the window loses them — this
/// file is what is still there tomorrow, so what matters is that it survives, stays small,
/// and never gets in the way of a sync.
/// </summary>
public class RunSummaryTests : IDisposable
{
    private readonly string _stateDir;
    private readonly StateStore _store;

    public RunSummaryTests()
    {
        _stateDir = Directory.CreateTempSubdirectory("foldersync-runs-").FullName;
        _store = new StateStore(_stateDir);
    }

    public void Dispose() => Directory.Delete(_stateDir, recursive: true);

    [Fact]
    public void NeverRun_HasNoSummary()
    {
        Assert.Null(_store.LoadRunSummary("Music"));
    }

    [Fact]
    public void SavedSummary_ComesBackWithItsFailures()
    {
        var finished = new DateTime(2026, 12, 13, 9, 30, 0, DateTimeKind.Utc);
        _store.SaveRunSummary("Music", new RunSummary
        {
            FinishedUtc = finished,
            Applied = 12,
            Failed = 1,
            Conflicts = 2,
            Failures = { new RunFailure("a/locked.mp3", "in use by another process") }
        });

        var loaded = _store.LoadRunSummary("Music");

        Assert.NotNull(loaded);
        Assert.Equal(finished, loaded!.FinishedUtc);
        Assert.Equal(12, loaded.Applied);
        Assert.Equal(1, loaded.Failed);
        Assert.Equal(2, loaded.Conflicts);
        Assert.False(loaded.Cancelled);

        var failure = Assert.Single(loaded.Failures);
        Assert.Equal("a/locked.mp3", failure.RelativePath);
        Assert.Equal("in use by another process", failure.Message);
    }

    [Fact]
    public void Summary_IsKeptApartFromTheSnapshot()
    {
        // Not a field on the snapshot, which reaches megabytes on a real pair: writing a few
        // counts must not rewrite all of it, and reading them back must not deserialize
        // every file entry. Saving one must therefore leave the other alone.
        _store.Save("Music", new PairSnapshot
        {
            Left = { ["song.mp3"] = new FileState { RelativePath = "song.mp3", SizeBytes = 1, LastWriteTimeUtc = DateTime.UtcNow } }
        });
        _store.SaveRunSummary("Music", new RunSummary { Applied = 3 });

        Assert.Contains("song.mp3", _store.Load("Music").Left.Keys);
        Assert.Equal(3, _store.LoadRunSummary("Music")!.Applied);
    }

    [Fact]
    public void Rename_CarriesTheSummaryOver()
    {
        _store.Save("Music Sync", new PairSnapshot());
        _store.SaveRunSummary("Music Sync", new RunSummary { Applied = 7 });

        Assert.True(_store.Rename("Music Sync", "Music"));

        Assert.Equal(7, _store.LoadRunSummary("Music")!.Applied);
        Assert.Null(_store.LoadRunSummary("Music Sync"));
    }

    [Fact]
    public void Rename_CarriesASummaryWithNoSnapshotBesideIt()
    {
        // A cancelled run writes the summary and deliberately skips the snapshot, so a pair
        // can have one without the other. Renaming used to stop at the missing snapshot.
        _store.SaveRunSummary("Music Sync", new RunSummary { Applied = 7, Cancelled = true });

        Assert.True(_store.Rename("Music Sync", "Music"));

        Assert.Equal(7, _store.LoadRunSummary("Music")!.Applied);
        Assert.Null(_store.LoadRunSummary("Music Sync"));
    }

    [Fact]
    public void Delete_TakesTheSummaryWithIt()
    {
        // Left behind, it would be picked up by the next pair created under the same name
        // and shown as that pair's own last run.
        _store.Save("Temp", new PairSnapshot());
        _store.SaveRunSummary("Temp", new RunSummary { Applied = 99 });

        _store.Delete("Temp");

        Assert.Null(_store.LoadRunSummary("Temp"));
    }

    [Fact]
    public void UnreadableSummary_ReadsAsNoneRatherThanThrowing()
    {
        // Deliberately unlike a corrupt snapshot, which throws: losing a snapshot leaves the
        // next run unable to tell a deletion from a file that was never there, while losing
        // this costs one line of text. Throwing would let a damaged history file stop a pair
        // syncing at all, which is a far worse outcome than a blank line.
        _store.SaveRunSummary("Music", new RunSummary { Applied = 1 });
        File.WriteAllText(Path.Combine(_stateDir, "Music.lastrun.json"), "{ not json");

        Assert.Null(_store.LoadRunSummary("Music"));
    }

    [Fact]
    public void From_KeepsACappedNumberOfFailures_AndCountsTheRest()
    {
        // A destination that has gone offline fails on every file at once. The file has to
        // stay small, but the count must still be honest about how many there were.
        var result = new ExecutionResult();
        for (var i = 0; i < RunSummary.MaxFailuresKept + 25; i++)
            result.Errors.Add(new FileError($"file-{i}.txt", "the device is not ready"));

        var summary = RunSummary.From(result, DateTime.UtcNow);

        Assert.Equal(RunSummary.MaxFailuresKept, summary.Failures.Count);
        Assert.Equal(25, summary.FailuresNotKept);
        Assert.Equal(RunSummary.MaxFailuresKept + 25, summary.Failed);
    }

    [Fact]
    public void From_CountsNothingUnkept_WhenEveryFailureFits()
    {
        var result = new ExecutionResult();
        result.Errors.Add(new FileError("one.txt", "access denied"));

        var summary = RunSummary.From(result, DateTime.UtcNow);

        Assert.Equal(0, summary.FailuresNotKept);
        Assert.Equal(1, summary.Failed);
    }
}
