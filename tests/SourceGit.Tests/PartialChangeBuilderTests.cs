using System.Text;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class PartialChangeBuilderTests
{
    [Fact]
    public async Task Build_UsesOnlySelectedHunksAndLines()
    {
        using var repo = new TestRepo();
        const string oldContent = "one\ntwo\nthree\nfour\n";
        repo.Write("a.txt", oldContent);
        repo.CommitAll("init");
        repo.Write("a.txt", "one\nTWO\nthree\nFOUR\n");

        var diff = await ReadDiffAsync(repo, new Change { Path = "a.txt", WorkTree = ChangeState.Modified });
        var oldBytes = Encoding.UTF8.GetBytes(oldContent);

        var excludedHunk = PartialChangeBuilder.Build(oldBytes, diff, new HashSet<int> { 4 }, new HashSet<int> { 4 });
        Assert.Equal("one\nTWO\nthree\nfour\n", Encoding.UTF8.GetString(excludedHunk));

        var excludedAddition = PartialChangeBuilder.Build(oldBytes, diff, new HashSet<int> { 2 }, new HashSet<int>());
        Assert.Equal("one\nthree\nFOUR\n", Encoding.UTF8.GetString(excludedAddition));

        var full = PartialChangeBuilder.Build(oldBytes, diff, new HashSet<int>(), new HashSet<int>());
        Assert.Equal("one\nTWO\nthree\nFOUR\n", Encoding.UTF8.GetString(full));
    }

    [Fact]
    public async Task Build_AddedFile_UsesSelectedLinesOnly()
    {
        using var repo = new TestRepo();
        repo.Write("base.txt", "base");
        repo.CommitAll("init");
        repo.Write("new.txt", "a\nb\nc\n");

        var diff = await ReadDiffAsync(repo, new Change { Path = "new.txt", WorkTree = ChangeState.Untracked });
        var target = PartialChangeBuilder.Build(Array.Empty<byte>(), diff, new HashSet<int> { 2 }, new HashSet<int>());
        Assert.Equal("a\nc\n", Encoding.UTF8.GetString(target));
    }

    [Fact]
    public async Task Build_PreservesNoNewlineAtEndOfFile()
    {
        using var repo = new TestRepo();
        const string oldContent = "one\ntwo\n";
        repo.Write("a.txt", oldContent);
        repo.CommitAll("init");
        repo.Write("a.txt", "one\ntwo\nthree");

        var diff = await ReadDiffAsync(repo, new Change { Path = "a.txt", WorkTree = ChangeState.Modified });
        var target = PartialChangeBuilder.Build(Encoding.UTF8.GetBytes(oldContent), diff, new HashSet<int>(), new HashSet<int>());
        Assert.Equal("one\ntwo\nthree", Encoding.UTF8.GetString(target));
    }

    [Fact]
    public async Task Build_PreservesCrlfLineEndings()
    {
        using var repo = new TestRepo();
        const string oldContent = "one\r\ntwo\r\n";
        repo.Write("a.txt", oldContent);
        repo.CommitAll("init");
        repo.Write("a.txt", "one\r\nTWO\r\n");

        var diff = await ReadDiffAsync(repo, new Change { Path = "a.txt", WorkTree = ChangeState.Modified });
        var target = PartialChangeBuilder.Build(Encoding.UTF8.GetBytes(oldContent), diff, new HashSet<int>(), new HashSet<int>());
        Assert.Equal("one\r\nTWO\r\n", Encoding.UTF8.GetString(target));
    }

    [Fact]
    public async Task Build_HandlesPureInsertionAndDeletionHunks()
    {
        using var repo = new TestRepo();
        const string oldContent = "one\ntwo\nthree\n";
        repo.Write("a.txt", oldContent);
        repo.CommitAll("init");
        var oldBytes = Encoding.UTF8.GetBytes(oldContent);

        repo.Write("a.txt", "one\ntwo\nINSERTED\nthree\n");
        var inserted = await ReadDiffAsync(repo, new Change { Path = "a.txt", WorkTree = ChangeState.Modified });
        Assert.Equal(
            "one\ntwo\nINSERTED\nthree\n",
            Encoding.UTF8.GetString(PartialChangeBuilder.Build(oldBytes, inserted, new HashSet<int>(), new HashSet<int>())));
        Assert.Equal(
            oldContent,
            Encoding.UTF8.GetString(PartialChangeBuilder.Build(oldBytes, inserted, new HashSet<int> { 3 }, new HashSet<int>())));

        repo.Write("a.txt", "one\nthree\n");
        var deleted = await ReadDiffAsync(repo, new Change { Path = "a.txt", WorkTree = ChangeState.Modified });
        Assert.Equal(
            "one\nthree\n",
            Encoding.UTF8.GetString(PartialChangeBuilder.Build(oldBytes, deleted, new HashSet<int>(), new HashSet<int>())));
        Assert.Equal(
            oldContent,
            Encoding.UTF8.GetString(PartialChangeBuilder.Build(oldBytes, deleted, new HashSet<int>(), new HashSet<int> { 2 })));
    }

    [Fact]
    public async Task Build_RenamedFile_UsesOriginalPathContent()
    {
        using var repo = new TestRepo();
        const string oldContent = "a\nb\nc\nd\n";
        repo.Write("old.txt", oldContent);
        repo.CommitAll("init");
        File.Move(Path.Combine(repo.Path, "old.txt"), Path.Combine(repo.Path, "new.txt"));
        repo.Write("new.txt", "a\nB\nc\nD\n");
        repo.Git("add", "-A");

        var change = new Change { Path = "new.txt", OriginalPath = "old.txt", WorkTree = ChangeState.Renamed };
        var diff = await ReadDiffAsync(repo, change);
        var target = PartialChangeBuilder.Build(
            Encoding.UTF8.GetBytes(oldContent),
            diff,
            new HashSet<int> { 4 },
            new HashSet<int> { 4 });

        Assert.Equal("a\nB\nc\nd\n", Encoding.UTF8.GetString(target));
    }

    private static async Task<TextDiff> ReadDiffAsync(TestRepo repo, Change change)
    {
        var result = await new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync();
        Assert.NotNull(result.TextDiff);
        return result.TextDiff;
    }
}
