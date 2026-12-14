using System.Text;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class ConflictSnapshotsTests
{
    [Fact]
    public async Task CaptureAndRestore_RestoresConflictStateAndKeepsResolvedContent()
    {
        using var repo = CreateConflictRepo(out _);

        repo.Write("a.txt", "resolved");
        var snapshot = await ConflictSnapshots.CaptureAsync(repo.Path, "a.txt");

        Assert.NotNull(snapshot);
        Assert.Equal(3, snapshot.Stages.Count);
        Assert.Equal("resolved", Encoding.UTF8.GetString(snapshot.Content));

        ConflictSnapshots.Save(repo.GitDir, snapshot);
        var loaded = ConflictSnapshots.LoadAll(repo.GitDir);
        var restoredSnapshot = Assert.Single(loaded);
        Assert.Equal(snapshot.Id, restoredSnapshot.Id);
        Assert.Equal(3, restoredSnapshot.Stages.Count);

        repo.Git("add", "a.txt");
        Assert.Contains("M  a.txt", repo.StatusLines());

        var result = await ConflictSnapshots.RestoreAsync(repo.Path, restoredSnapshot);

        Assert.Equal(ConflictRestoreResult.Success, result);
        Assert.Contains("UU a.txt", repo.StatusLines());
        Assert.Equal("resolved", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Contains("a.txt", repo.Git("ls-files", "-u"));

        ConflictSnapshots.Delete(repo.GitDir, restoredSnapshot);
        Assert.Empty(ConflictSnapshots.LoadAll(repo.GitDir));
    }

    [Fact]
    public async Task Restore_WhenHeadChanged_IsStale()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one");
        repo.CommitAll("one");

        var snapshot = await ConflictSnapshots.CaptureAsync(repo.Path, "a.txt");
        Assert.NotNull(snapshot);
        Assert.Empty(snapshot.Stages);

        repo.Write("a.txt", "two");
        repo.CommitAll("two");

        var result = await ConflictSnapshots.RestoreAsync(repo.Path, snapshot);
        Assert.Equal(ConflictRestoreResult.Stale, result);
    }

    private static TestRepo CreateConflictRepo(out string mainBranch)
    {
        var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("keep.txt", "base");
        repo.CommitAll("init");

        mainBranch = repo.Git("branch", "--show-current");
        repo.Git("checkout", "-b", "side");
        repo.Write("a.txt", "theirs");
        repo.CommitAll("side");
        repo.Git("checkout", mainBranch);
        repo.Write("a.txt", "ours");
        repo.CommitAll("ours");

        var failed = false;
        try
        {
            repo.Git("merge", "side");
        }
        catch (InvalidOperationException)
        {
            failed = true;
        }

        Assert.True(failed);
        Assert.Contains("UU a.txt", repo.StatusLines());
        return repo;
    }
}
