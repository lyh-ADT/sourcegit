using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class QueryLocalChangesTests
{
    [Fact]
    public async Task QueryLocalChanges_ParsesPorcelainV2PathsAndRenames()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("b.txt", "base");
        repo.CommitAll("init");

        repo.Write("a.txt", "changed");
        repo.Git("mv", "b.txt", "moved name.txt");
        repo.Write("moved name.txt", "changed");
        repo.Write("space name.txt", "untracked");

        var changes = await new QueryLocalChanges(repo.Path, true, true).GetResultAsync();

        var modified = Assert.Single(changes, change => change.Path == "a.txt");
        Assert.Equal(ChangeState.Modified, modified.WorkTree);

        var renamed = Assert.Single(changes, change => change.Path == "moved name.txt");
        Assert.Equal(ChangeState.Renamed, renamed.Index);
        Assert.Equal("b.txt", renamed.OriginalPath);

        var untracked = Assert.Single(changes, change => change.Path == "space name.txt");
        Assert.Equal(ChangeState.Untracked, untracked.WorkTree);
    }
}
