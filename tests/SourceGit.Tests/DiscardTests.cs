using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class DiscardTests
{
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
