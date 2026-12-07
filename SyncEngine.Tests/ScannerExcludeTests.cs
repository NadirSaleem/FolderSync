using Xunit;

namespace FolderSync.Engine.Tests;

/// <summary>
/// Covers Scanner.IsExcluded's pattern rules. Before these, exclude patterns were matched
/// against the file name alone, so no folder-shaped pattern ("node_modules", "bin/Debug")
/// could ever match anything.
///
/// Relative paths here use '/' separators because that's what Scanner.Scan normalises to
/// before testing a path against the patterns.
/// </summary>
public class ScannerExcludeTests
{
    [Fact]
    public void NoPatterns_ExcludesNothing()
    {
        Assert.False(Scanner.IsExcluded("anything/at/all.txt", Array.Empty<string>()));
    }

    [Theory]
    // File-name patterns — the only form that worked before, so these guard the old behaviour.
    [InlineData("*.tmp", "a.tmp", true)]
    [InlineData("*.tmp", "sub/deep/a.tmp", true)]
    [InlineData("*.tmp", "a.txt", false)]
    [InlineData("Thumbs.db", "Thumbs.db", true)]
    [InlineData("Thumbs.db", "pics/holiday/Thumbs.db", true)]
    [InlineData("Thumbs.db", "pics/Thumbs.db.bak", false)]
    // Matching is case-insensitive, as Windows paths are.
    [InlineData("thumbs.DB", "Thumbs.db", true)]
    [InlineData("*.TMP", "a.tmp", true)]
    // A bare folder name excludes that folder's contents at any depth.
    [InlineData("node_modules", "node_modules/index.js", true)]
    [InlineData("node_modules", "src/app/node_modules/deep/index.js", true)]
    [InlineData("node_modules", "src/app.js", false)]
    // ...but only on a whole segment — a folder that merely starts with it is untouched.
    [InlineData("node_modules", "node_modules_backup/index.js", false)]
    // A pattern with a '/' is anchored at the scan root.
    [InlineData("bin/Debug", "bin/Debug/app.exe", true)]
    [InlineData("bin/Debug", "bin/Debug/net8.0/win-x64/app.exe", true)]
    [InlineData("bin/Debug", "bin/Debug", true)]
    [InlineData("bin/Debug", "bin/Release/app.exe", false)]
    [InlineData("bin/Debug", "src/bin/Debug/app.exe", false)]
    // Backslashes are interchangeable with '/', since that's how Windows users write paths.
    [InlineData(@"bin\Debug", "bin/Debug/app.exe", true)]
    [InlineData(@"node_modules\", "node_modules/index.js", true)]
    // Trailing "/" and "/*" are both ways of writing "this folder's contents".
    [InlineData("node_modules/", "node_modules/index.js", true)]
    [InlineData("node_modules/*", "node_modules/index.js", true)]
    [InlineData("bin/Debug/*", "bin/Debug/app.exe", true)]
    // A leading '/' just means root-anchored, which path patterns already are.
    [InlineData("/bin/Debug", "bin/Debug/app.exe", true)]
    // '*' spans separators, so "*/obj" reaches any depth below the root...
    [InlineData("*/obj", "src/obj/file.o", true)]
    [InlineData("*/obj", "src/nested/deeper/obj/file.o", true)]
    // ...but not the root itself: a root-level obj needs the bare-name form.
    [InlineData("*/obj", "obj/file.o", false)]
    [InlineData("obj", "obj/file.o", true)]
    // Blank and whitespace-only patterns are ignored rather than matching everything.
    [InlineData("", "a.txt", false)]
    [InlineData("   ", "a.txt", false)]
    [InlineData("/", "a.txt", false)]
    public void Pattern_MatchesExpectedPaths(string pattern, string relativePath, bool expected)
    {
        Assert.Equal(expected, Scanner.IsExcluded(relativePath, new[] { pattern }));
    }

    [Fact]
    public void AnyMatchingPatternExcludes_EvenWhenOthersDoNot()
    {
        var patterns = new[] { "*.bak", "node_modules", "*.tmp" };

        Assert.True(Scanner.IsExcluded("src/node_modules/a.js", patterns));
        Assert.False(Scanner.IsExcluded("src/a.js", patterns));
    }

    [Fact]
    public void Scan_AppliesPatterns_IncludingFolderAndAnchoredForms()
    {
        var root = Directory.CreateTempSubdirectory("foldersync-exclude-").FullName;
        try
        {
            string[] files =
            [
                "a.txt",
                "b.tmp",
                "Thumbs.db",
                "node_modules/c.js",
                "node_modules/deep/d.js",
                "src/e.txt",
                "src/obj/f.o",
                "bin/Debug/g.exe",
                "src/bin/Debug/h.exe"
            ];

            foreach (var file in files)
            {
                var fullPath = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, "x");
            }

            var pair = new FolderPair
            {
                Name = "test",
                LeftPath = root,
                RightPath = "R",
                Mode = SyncMode.Echo,
                ExcludePatterns = ["*.tmp", "Thumbs.db", "node_modules", "bin/Debug"]
            };

            var scanned = Scanner.Scan(root, pair).Keys.OrderBy(k => k).ToArray();

            // "bin/Debug" is root-anchored, so src/bin/Debug survives while bin/Debug does not.
            Assert.Equal(
                ["a.txt", "src/bin/Debug/h.exe", "src/e.txt", "src/obj/f.o"],
                scanned);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
