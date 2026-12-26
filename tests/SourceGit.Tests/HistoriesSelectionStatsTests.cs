using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SourceGit.Models;
using SourceGit.ViewModels;

namespace SourceGit.Tests;

public class HistoriesSelectionStatsTests
{
    [AvaloniaFact]
    public async Task SelectedCommits_ComputeAndResetLineStats_AndReuseCache()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("root");
        repo.Write("a.txt", "one\nTWO\n");
        repo.CommitAll("modify");
        repo.Write("b.txt", "x\ny\nz\n");
        repo.CommitAll("add");

        var shas = repo.Git("rev-list", "--reverse", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var model = new Repository(false, repo.Path, repo.GitDir);
        var histories = new Histories(model);
        var selected = shas.Select(sha => new Commit { SHA = sha }).ToList();

        histories.SelectedCommits = selected;
        await WaitForAsync(() => histories.SelectionStats.IsReady);

        Assert.True(histories.SelectionStats.IsShown);
        Assert.Equal(3, histories.SelectionStats.Count);
        Assert.Equal(6, histories.SelectionStats.AddedLines);
        Assert.Equal(1, histories.SelectionStats.DeletedLines);
        Assert.Equal(7, histories.SelectionStats.TotalLines);

        histories.SelectedCommits = new List<Commit>();
        Assert.False(histories.SelectionStats.IsShown);
        Assert.Equal(0, histories.SelectionStats.Count);

        // All three commit stats are cached now, so the second selection is synchronous.
        histories.SelectedCommits = selected;
        Assert.True(histories.SelectionStats.IsReady);
        Assert.Equal(7, histories.SelectionStats.TotalLines);
    }

    [AvaloniaFact]
    public async Task SingleSelectedCommit_ShowsLineStats()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("root");
        repo.Write("a.txt", "one\nTWO\n");
        repo.CommitAll("modify");
        repo.Write("b.txt", "x\ny\nz\n");
        repo.CommitAll("add");

        var shas = repo.Git("rev-list", "--reverse", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var model = new Repository(false, repo.Path, repo.GitDir);
        var histories = new Histories(model);
        var selected = shas.Select(sha => new Commit { SHA = sha }).ToList();

        histories.SelectedCommits = [selected[^1]];
        await WaitForAsync(() => histories.SelectionStats.IsReady);

        Assert.True(histories.SelectionStats.IsShown);
        Assert.Equal(1, histories.SelectionStats.Count);
        Assert.Equal(3, histories.SelectionStats.AddedLines);
        Assert.Equal(0, histories.SelectionStats.DeletedLines);
        Assert.Equal(3, histories.SelectionStats.TotalLines);

        histories.SelectedCommits = [];
        Assert.False(histories.SelectionStats.IsShown);
        Assert.Equal(0, histories.SelectionStats.Count);
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        for (var i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (ready())
                return;

            await Task.Delay(20);
        }

        Assert.True(ready());
    }
}
