using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SourceGit.Models;
using SourceGit.ViewModels;
using SourceGit.Views;

namespace SourceGit.Tests;

public class WorkingCopyHeadlessTests : IDisposable
{
    private readonly string _root;
    private readonly string _repoPath;
    private readonly string _gitDir;

    public WorkingCopyHeadlessTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sourcegit-ui-" + Guid.NewGuid().ToString("N"));
        _repoPath = Path.Combine(_root, "repo");
        _gitDir = Path.Combine(_root, "git");
        Directory.CreateDirectory(_repoPath);
        Directory.CreateDirectory(_gitDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }

    [AvaloniaFact]
    public void View_RendersCheckboxForEveryChange_AndCheckboxUpdatesCommitSelection()
    {
        var vm = CreateViewModel();
        vm.SetData(new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        });

        var view = new SourceGit.Views.WorkingCopy { DataContext = vm };
        var window = Show(view);

        var checkboxes = FindChangeCheckboxes(view);
        Assert.Equal(2, checkboxes.Count);

        var a = checkboxes.First(box => ((Change)box.DataContext).Path == "a.txt");
        Assert.True(a.IsChecked);

        a.IsChecked = false;
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.Unstaged.First(change => change.Path == "a.txt").IsChecked);
        Assert.Single(vm.Staged);
        Assert.Equal("b.txt", vm.Staged[0].Path);

        window.Close();
    }

    [AvaloniaFact]
    public void ChangingChangelistNameAndSwitching_KeepTheViewAndViewModelInSync()
    {
        var vm = CreateViewModel();
        vm.SetData(new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
        });

        var view = new SourceGit.Views.WorkingCopy { DataContext = vm };
        var window = Show(view);

        var create = view.FindControl<Button>("CreateChangelistButton");
        var remove = view.FindControl<Button>("RemoveChangelistButton");
        var selector = view.FindControl<ComboBox>("ChangelistSelector");
        var nameBox = view.FindControl<TextBox>("ChangelistNameBox");
        Assert.NotNull(create);
        Assert.NotNull(remove);
        Assert.NotNull(selector);
        Assert.NotNull(nameBox);

        Assert.False(remove.IsEnabled);

        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Changelists.Count);
        Assert.Same(vm.ActiveChangelist, selector.SelectedItem);
        Assert.Empty(vm.Unstaged);
        Assert.True(remove.IsEnabled);

        nameBox.Text = "Feature A";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Feature A", vm.ActiveChangelist.Name);

        selector.SelectedItem = vm.Changelists[0];
        Dispatcher.UIThread.RunJobs();
        Assert.Same(vm.Changelists[0], vm.ActiveChangelist);
        Assert.Single(FindChangeCheckboxes(view));

        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        var only = Assert.Single(vm.Changelists);
        Assert.Contains("a.txt", only.Files);
        Assert.Same(only, selector.SelectedItem);
        Assert.False(remove.IsEnabled);

        window.Close();
    }

    [AvaloniaFact]
    public void TreeViewMode_ShowsCheckboxesForFilesAndKeepsBinding()
    {
        var preferences = SourceGit.ViewModels.Preferences.Instance;
        var oldMode = preferences.ChangeViewMode;
        try
        {
            preferences.ChangeViewMode = ChangeViewMode.Tree;

            var vm = CreateViewModel();
            vm.SetData(new List<Change>
            {
                Raw(ChangeState.None, ChangeState.Modified, "dir/a.txt"),
                Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
            });

            var view = new SourceGit.Views.WorkingCopy { DataContext = vm };
            var window = Show(view);

            var checkboxes = view.GetVisualDescendants()
                .OfType<CheckBox>()
                .Where(box => box.DataContext is ChangeTreeNode node && node.Change != null && box.IsVisible)
                .ToList();
            Assert.Equal(2, checkboxes.Count);

            var checkbox = checkboxes.First(box => ((ChangeTreeNode)box.DataContext).Change.Path == "dir/a.txt");
            Assert.True(checkbox.IsChecked);
            checkbox.IsChecked = false;
            Dispatcher.UIThread.RunJobs();

            Assert.False(vm.Unstaged.First(change => change.Path == "dir/a.txt").IsChecked);
            Assert.Single(vm.Staged);

            window.Close();
        }
        finally
        {
            preferences.ChangeViewMode = oldMode;
        }
    }

    [AvaloniaFact]
    public async Task MarkResolved_CanBeUndoneFromTheChangesToolbar()
    {
        using var repo = CreateConflictRepo();
        repo.Write("a.txt", "resolved");

        var model = new SourceGit.ViewModels.Repository(false, repo.Path, repo.GitDir);
        model.Open();
        var vm = model.WorkingCopy;
        var change = new Change
        {
            Path = "a.txt",
            WorkTree = ChangeState.Conflicted,
            Index = ChangeState.None,
            ConflictReason = ConflictReason.BothModified,
        };

        await vm.MarkResolvedAsync(new List<Change> { change });
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.CanUndoMarkResolved);
        Assert.Contains("M  a.txt", repo.StatusLines());

        var view = new SourceGit.Views.WorkingCopy { DataContext = vm };
        var window = Show(view);
        var undo = view.FindControl<Button>("UndoResolvedButton");
        Assert.NotNull(undo);
        Assert.True(undo.IsVisible);

        await vm.UndoMarkResolvedAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.CanUndoMarkResolved);
        Assert.False(undo.IsVisible);
        Assert.Contains("UU a.txt", repo.StatusLines());
        Assert.Equal("resolved", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));

        window.Close();
        model.Close();
    }

    [AvaloniaFact]
    public void NewChange_IsRenderedWhenItsChangelistBecomesActive()
    {
        var vm = CreateViewModel();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
        };
        vm.SetData(raw);

        var view = new SourceGit.Views.WorkingCopy { DataContext = vm };
        var window = Show(view);

        view.FindControl<Button>("CreateChangelistButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(FindChangeCheckboxes(view));

        raw.Add(Raw(ChangeState.None, ChangeState.Modified, "b.txt"));
        vm.SetData(raw);
        Dispatcher.UIThread.RunJobs();

        var checkboxes = FindChangeCheckboxes(view);
        var checkbox = Assert.Single(checkboxes);
        Assert.Equal("b.txt", ((Change)checkbox.DataContext).Path);
        Assert.True(checkbox.IsChecked);

        window.Close();
    }

    private SourceGit.ViewModels.WorkingCopy CreateViewModel()
    {
        var repo = new SourceGit.ViewModels.Repository(false, _repoPath, _gitDir);
        return new SourceGit.ViewModels.WorkingCopy(repo);
    }

    private static Window Show(Control content)
    {
        var window = new Window
        {
            Width = 1280,
            Height = 720,
            Content = content,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static List<CheckBox> FindChangeCheckboxes(Control view)
    {
        return view.GetVisualDescendants()
            .OfType<CheckBox>()
            .Where(box => box.DataContext is Change && box.IsVisible)
            .ToList();
    }

    private static Change Raw(ChangeState index, ChangeState workTree, string path)
    {
        var change = new Change { Path = path };
        change.Set(index, workTree);
        return change;
    }

    private static TestRepo CreateConflictRepo()
    {
        var repo = new TestRepo();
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

        return repo;
    }
}
