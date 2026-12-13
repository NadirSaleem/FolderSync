using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Everything the app keeps under the user's profile has to come from one place.
///
/// It did not. <see cref="StateStore"/> worked its directory out from
/// <c>LocalApplicationData</c> itself, the same way <see cref="AppPaths"/> does, so the
/// location was written down in two files. Pointing the app at a different profile moved
/// pairs.json and settings.json and left the snapshots behind in the real one — which is how
/// a throwaway test pair's snapshot ended up in a live State folder during development.
///
/// These are cheap, obvious-looking assertions, and that is the point: the bug was not a
/// subtle one, it was two correct-looking copies of the same expression.
/// </summary>
public class AppPathsTests
{
    [Fact]
    public void StateDirectory_SitsInsideTheSameConfigFolderAsPairsJson()
    {
        Assert.Equal(
            Path.GetDirectoryName(AppPaths.PairsFilePath),
            Path.GetDirectoryName(AppPaths.StateDirectoryPath));
    }

    [Fact]
    public void SettingsAndPairs_ShareThatFolderToo()
    {
        Assert.Equal(
            Path.GetDirectoryName(AppPaths.PairsFilePath),
            Path.GetDirectoryName(AppPaths.SettingsFilePath));
    }

    [Fact]
    public void StateStore_GivenNoDirectory_UsesTheOneAppPathsNames()
    {
        // The assertion that actually catches a second copy of the path reappearing. Writes
        // nothing: the constructor only ensures the folder exists, and the app creates it on
        // every real launch anyway.
        Assert.Equal(AppPaths.StateDirectoryPath, new StateStore().StateDirectory);
    }

    /// <summary>
    /// The one assertion here that protects live data. Tidying the path into one place must
    /// not change what that path resolves to: every pair already installed has its snapshot
    /// at the old location, and a pair that cannot find its snapshot is treated as a first
    /// run — which cannot tell a deletion from a file that was never there, so a file deleted
    /// on one side gets copied back from the other instead of being removed. Spelled out the
    /// long way on purpose, rather than reusing <see cref="AppPaths"/>, which would assert
    /// nothing.
    /// </summary>
    [Fact]
    public void StateDirectory_IsStillWhereReleasedVersionsPutIt()
    {
        Assert.Equal(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FolderSync", "State"),
            AppPaths.StateDirectoryPath);
    }

    [Fact]
    public void StateStore_GivenADirectory_UsesThatInstead()
    {
        var dir = Directory.CreateTempSubdirectory("foldersync-paths-").FullName;
        try
        {
            Assert.Equal(dir, new StateStore(dir).StateDirectory);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
