using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SourceGit.Models;
using SourceGit.ViewModels;

namespace SourceGit.Tests;

public class HistoriesViewStatsTests
{
    [AvaloniaFact]
    public async Task SelectedCommitsPanel_ShowsLineTotals()
    {
        using var repo = CreateRepo(out var commits);
        var model = new Repository(false, repo.Path, repo.GitDir);
        var histories = new Histories(model)
        {
            Commits = commits,
            SelectedCommits = commits.ToList(),
        };

        await WaitForAsync(() => histories.SelectionStats.IsReady);
        Assert.Equal(7, histories.SelectionStats.TotalLines);

        var view = new SourceGit.Views.Histories { DataContext = histories };
        var window = new Window { Width = 1280, Height = 720, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
        Assert.Contains(SourceGit.App.Text("Histories.Selected.Lines"), texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task RevisionCompare_ShowsSelectedCommitLineTotals()
    {
        using var repo = CreateRepo(out var commits);
        var model = new Repository(false, repo.Path, repo.GitDir);
        var histories = new Histories(model)
        {
            Commits = commits,
            SelectedCommits = commits.Skip(1).ToList(),
        };

        await WaitForAsync(() => histories.SelectionStats.IsReady);
        Assert.Equal(5, histories.SelectionStats.TotalLines);

        var view = new SourceGit.Views.Histories { DataContext = histories };
        var window = new Window { Width = 1280, Height = 720, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
        Assert.Contains(SourceGit.App.Text("Histories.Selected.Lines"), texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SingleCommitSelection_ShowsLineTotals()
    {
        using var repo = CreateRepo(out var commits);
        var model = new Repository(false, repo.Path, repo.GitDir);
        var histories = new Histories(model)
        {
            Commits = commits,
            SelectedCommits = [commits[^1]],
        };

        await WaitForAsync(() => histories.SelectionStats.IsReady);
        Assert.Equal(2, histories.SelectionStats.TotalLines);

        var view = new SourceGit.Views.Histories { DataContext = histories };
        var window = new Window { Width = 1280, Height = 720, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
        Assert.Contains(SourceGit.App.Text("Histories.Selected.Lines"), texts);
        window.Close();
    }

    private static TestRepo CreateRepo(out List<Commit> commits)
    {
        var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("root");
        repo.Write("b.txt", "x\ny\nz\n");
        repo.CommitAll("add");
        repo.Write("a.txt", "one\nTWO\n");
        repo.CommitAll("modify");

        var shas = repo.Git("rev-list", "--reverse", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        commits = shas.Select(sha => new Commit { SHA = sha }).ToList();
        return repo;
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
