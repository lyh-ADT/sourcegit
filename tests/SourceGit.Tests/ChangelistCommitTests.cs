using System.Text;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class ChangelistCommitTests
{
    [Fact]
    public async Task CommitAsync_CommitsOnlySelectedFiles_AndLeavesOtherIndexStatesUntouched()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("b.txt", "base");
        repo.Write("c.txt", "base");
        repo.Write("del.txt", "base");
        repo.CommitAll("init");

        repo.Write("a.txt", "A");
        repo.Write("b.txt", "B");
        repo.Write("c.txt", "C");
        repo.Delete("del.txt");
        repo.Write("new.txt", "NEW");
        repo.Git("add", "c.txt");

        var selected = new List<Change>
        {
            new() { Path = "a.txt", WorkTree = ChangeState.Modified },
            new() { Path = "del.txt", WorkTree = ChangeState.Deleted },
            new() { Path = "new.txt", WorkTree = ChangeState.Untracked },
        };

        var success = await ChangelistCommit.CommitAsync(repo.Path, selected, "changelist commit", false, false, false, false);

        Assert.True(success);
        Assert.Equal("changelist commit", repo.Git("log", "-1", "--pretty=%s"));
        Assert.Equal("A", repo.Git("show", "HEAD:a.txt"));
        Assert.Equal("NEW", repo.Git("show", "HEAD:new.txt"));
        Assert.Equal(string.Empty, repo.Git("ls-tree", "--name-only", "HEAD", "--", "del.txt"));

        var committedFiles = repo.Git("show", "--name-only", "--pretty=format:", "HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .ToArray();
        Assert.DoesNotContain("b.txt", committedFiles);
        Assert.DoesNotContain("c.txt", committedFiles);

        // c.txt was staged and not selected: its staged state must survive the commit.
        Assert.Equal("c.txt", repo.Git("diff", "--cached", "--name-only"));
        var status = repo.StatusLines();
        Assert.Contains(" M b.txt", status);
        Assert.Contains("M  c.txt", status);
        Assert.DoesNotContain(status, x => x.EndsWith("a.txt") || x.EndsWith("new.txt") || x.EndsWith("del.txt"));
    }

    [Fact]
    public async Task CommitAsync_RenameWithModification_CommitsBothPaths()
    {
        using var repo = new TestRepo();
        repo.Write("old.txt", "old");
        repo.Write("other.txt", "base");
        repo.CommitAll("init");

        var oldPath = Path.Combine(repo.Path, "old.txt");
        var newPath = Path.Combine(repo.Path, "new.txt");
        File.Move(oldPath, newPath);
        repo.Write("new.txt", "renamed");
        repo.Write("other.txt", "changed");

        var selected = new List<Change>
        {
            new() { Path = "new.txt", OriginalPath = "old.txt", WorkTree = ChangeState.Renamed },
        };

        var success = await ChangelistCommit.CommitAsync(repo.Path, selected, "rename", false, false, false, false);

        Assert.True(success);
        Assert.Equal("renamed", repo.Git("show", "HEAD:new.txt"));
        Assert.Equal(string.Empty, repo.Git("ls-tree", "--name-only", "HEAD", "--", "old.txt"));
        var status = repo.StatusLines();
        Assert.Contains(" M other.txt", status);
        Assert.DoesNotContain(status, x => x.EndsWith("old.txt") || x.EndsWith("new.txt"));
    }

    [Fact]
    public async Task CommitAsync_WorksInUnbornRepository()
    {
        using var repo = new TestRepo();
        repo.Write("one.txt", "1");

        var success = await ChangelistCommit.CommitAsync(
            repo.Path,
            new List<Change> { new() { Path = "one.txt", WorkTree = ChangeState.Untracked } },
            "root commit",
            false,
            false,
            false,
            false);

        Assert.True(success);
        Assert.Equal("root commit", repo.Git("log", "-1", "--pretty=%s"));
        Assert.Equal("1", repo.Git("show", "HEAD:one.txt"));
        Assert.Empty(repo.StatusLines());
    }

    [Fact]
    public async Task CommitAsync_PartialContents_CommitsOnlySelectedHunksAndLines()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\nthree\nfour\n");
        repo.CommitAll("init");
        repo.Write("a.txt", "one\nTWO\nthree\nFOUR\n");

        var selected = new List<Change>
        {
            new() { Path = "a.txt", WorkTree = ChangeState.Modified },
        };
        var partial = new Dictionary<string, byte[]>
        {
            ["a.txt"] = Encoding.UTF8.GetBytes("one\nTWO\nthree\nfour\n"),
        };

        var success = await ChangelistCommit.CommitAsync(
            repo.Path,
            selected,
            "partial commit",
            false,
            false,
            false,
            false,
            log: null,
            partialContents: partial);

        Assert.True(success);
        Assert.Equal("one\nTWO\nthree\nfour", repo.Git("show", "HEAD:a.txt"));
        Assert.Equal("one\nTWO\nthree\nFOUR\n", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Equal(string.Empty, repo.Git("diff", "--cached", "--name-only"));
        Assert.Contains(" M a.txt", repo.StatusLines());
    }

    [Fact]
    public async Task CommitAsync_PartialContents_WorksForAddedFiles()
    {
        using var repo = new TestRepo();
        repo.Write("base.txt", "base");
        repo.CommitAll("init");
        repo.Write("new.txt", "a\nb\nc\n");

        var selected = new List<Change>
        {
            new() { Path = "new.txt", WorkTree = ChangeState.Untracked },
        };
        var partial = new Dictionary<string, byte[]>
        {
            ["new.txt"] = Encoding.UTF8.GetBytes("a\nc\n"),
        };

        var success = await ChangelistCommit.CommitAsync(
            repo.Path,
            selected,
            "partial add",
            false,
            false,
            false,
            false,
            log: null,
            partialContents: partial);

        Assert.True(success);
        Assert.Equal("a\nc", repo.Git("show", "HEAD:new.txt"));
        Assert.Equal("a\nb\nc\n", File.ReadAllText(Path.Combine(repo.Path, "new.txt")));
        Assert.Equal(string.Empty, repo.Git("diff", "--cached", "--name-only"));
        Assert.Contains(" M new.txt", repo.StatusLines());
    }

    [Fact]
    public async Task CommitAsync_PartialContents_WorksForDeletedFiles()
    {
        using var repo = new TestRepo();
        repo.Write("del.txt", "one\ntwo\nthree\n");
        repo.CommitAll("init");
        repo.Delete("del.txt");

        var selected = new List<Change>
        {
            new() { Path = "del.txt", WorkTree = ChangeState.Deleted },
        };
        var partial = new Dictionary<string, byte[]>
        {
            ["del.txt"] = Encoding.UTF8.GetBytes("one\nthree\n"),
        };

        var success = await ChangelistCommit.CommitAsync(
            repo.Path,
            selected,
            "partial delete",
            false,
            false,
            false,
            false,
            log: null,
            partialContents: partial);

        Assert.True(success);
        Assert.Equal("one\nthree", repo.Git("show", "HEAD:del.txt"));
        Assert.False(File.Exists(Path.Combine(repo.Path, "del.txt")));
        Assert.Contains(" D del.txt", repo.StatusLines());
    }
}
