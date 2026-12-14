using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class DiscardTests
{
    [Fact]
    public async Task Backup_KeepsWorkingTreeIntactAndAllowsRecoveryAfterDiscard()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("b.txt", "base");
        repo.CommitAll("init");

        repo.Write("a.txt", "A");
        repo.Write("b.txt", "B");
        repo.Git("add", "b.txt");
        repo.Write("untracked.txt", "U");

        var backup = await DiscardBackup.CreateAsync(repo.Path);

        Assert.True(backup.Success);
        Assert.True(backup.Created);
        Assert.Contains("SOURCEGIT_DISCARD_BACKUP", repo.Git("stash", "list"));
        Assert.Contains(" M a.txt", repo.StatusLines());
        Assert.Contains("M  b.txt", repo.StatusLines());
        Assert.Contains("?? untracked.txt", repo.StatusLines());

        var changes = new List<Change>
        {
            new() { Path = "a.txt", WorkTree = ChangeState.Modified },
            new() { Path = "b.txt", WorkTree = ChangeState.Modified },
            new() { Path = "untracked.txt", WorkTree = ChangeState.Untracked },
        };
        await Discard.ChangesAsync(repo.Path, changes, null);
        Assert.Empty(repo.StatusLines());

        // The backup stash can restore the discarded state, including the staged state.
        repo.Git("stash", "apply", "--index", "stash@{0}");
        Assert.Contains(" M a.txt", repo.StatusLines());
        Assert.Contains("M  b.txt", repo.StatusLines());
        Assert.Contains("?? untracked.txt", repo.StatusLines());
    }

    [Fact]
    public async Task Backup_IsNotCreatedWhenRepositoryHasUnmergedEntries()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("keep.txt", "base");
        repo.CommitAll("init");
        var mainBranch = repo.Git("branch", "--show-current");
        repo.Git("checkout", "-b", "side");
        repo.Write("a.txt", "theirs");
        repo.CommitAll("side");
        repo.Git("checkout", mainBranch);
        repo.Write("a.txt", "ours");
        repo.CommitAll("ours");
        try
        {
            repo.Git("merge", "side");
        }
        catch (InvalidOperationException)
        {
        }

        var backup = await DiscardBackup.CreateAsync(repo.Path);

        Assert.False(backup.Success);
        Assert.False(backup.Created);
        Assert.Contains("UU a.txt", repo.StatusLines());
        Assert.Equal(string.Empty, repo.Git("stash", "list"));
    }

    [Fact]
    public async Task ChangesAsync_DiscardsTrackedAndUntrackedCombinedChanges()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("b.txt", "base");
        repo.CommitAll("init");

        repo.Write("a.txt", "A");
        repo.Write("b.txt", "B");
        repo.Git("add", "b.txt");
        repo.Write("untracked.txt", "U");

        var changes = new List<Change>
        {
            new() { Path = "a.txt", WorkTree = ChangeState.Modified },
            new() { Path = "b.txt", WorkTree = ChangeState.Modified },
            new() { Path = "untracked.txt", WorkTree = ChangeState.Untracked },
        };

        await Discard.ChangesAsync(repo.Path, changes, null);

        Assert.Empty(repo.StatusLines());
        Assert.Equal("base", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(repo.Path, "b.txt")));
        Assert.False(File.Exists(Path.Combine(repo.Path, "untracked.txt")));
    }
}
