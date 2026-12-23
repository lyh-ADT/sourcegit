using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class QueryCommitLineStatsTests
{
    [Fact]
    public async Task RunAsync_ReturnsPerCommitAndAggregateStats()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("root");

        repo.Write("a.txt", "one\nTWO\n");
        repo.CommitAll("modify");

        repo.Write("b.txt", "x\ny\nz\n");
        repo.CommitAll("add");

        var shas = repo.Git("rev-list", "--reverse", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var all = await QueryCommitLineStats.RunAsync(repo.Path, shas);
        Assert.Equal(3, all.Count);
        Assert.Equal(2, all[shas[0]].AddedLines);
        Assert.Equal(0, all[shas[0]].DeletedLines);
        Assert.Equal(1, all[shas[1]].AddedLines);
        Assert.Equal(1, all[shas[1]].DeletedLines);
        Assert.Equal(3, all[shas[2]].AddedLines);
        Assert.Equal(0, all[shas[2]].DeletedLines);

        var subset = await QueryCommitLineStats.RunAsync(repo.Path, new[] { shas[1], shas[2] });
        Assert.Equal(2, subset.Count);
        Assert.Equal(4, subset.Values.Sum(stats => stats.AddedLines));
        Assert.Equal(1, subset.Values.Sum(stats => stats.DeletedLines));
    }

    [Fact]
    public async Task RunAsync_IncludesEmptyCommitsAsZero()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "line\n");
        repo.CommitAll("root");
        repo.Git("commit", "--allow-empty", "-m", "empty");

        var empty = repo.Git("rev-parse", "HEAD");
        var result = await QueryCommitLineStats.RunAsync(repo.Path, new[] { empty });

        Assert.Equal(0, result[empty].AddedLines);
        Assert.Equal(0, result[empty].DeletedLines);
    }
}
