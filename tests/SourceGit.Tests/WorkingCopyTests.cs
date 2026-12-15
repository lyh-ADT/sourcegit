using System.Reflection;
using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;

namespace SourceGit.Tests;

public class WorkingCopyTests : IDisposable
{
    private readonly string _root;
    private readonly string _repoPath;
    private readonly string _gitDir;

    public WorkingCopyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sourcegit-wc-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void NewRepository_HasOneDefaultChangelist()
    {
        var wc = CreateWorkingCopy();

        var list = Assert.Single(wc.Changelists);
        Assert.Same(list, wc.ActiveChangelist);
        Assert.Empty(list.Files);
    }

    [Fact]
    public void SetData_AssignsAllChangesToActiveChangelist_AndChecksThemByDefault()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Untracked, "b.txt"),
            Raw(ChangeState.Added, ChangeState.None, "c.txt"),
        };

        wc.SetData(raw);

        Assert.Equal(["a.txt", "b.txt", "c.txt"], wc.ActiveChangelist.Files.OrderBy(x => x));
        Assert.Equal(3, wc.Staged.Count);
        Assert.All(wc.Unstaged, change => Assert.True(change.IsChecked));
        Assert.Contains(wc.Unstaged, change => change.Path == "c.txt" && change.WorkTree == ChangeState.Added);
    }

    [Fact]
    public void UncheckingFile_RemovesItFromCommitSelection()
    {
        var wc = CreateWorkingCopy();
        wc.SetData(new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        });

        wc.Unstaged.First(change => change.Path == "a.txt").IsChecked = false;

        Assert.Single(wc.Staged);
        Assert.DoesNotContain(wc.Staged, change => change.Path == "a.txt");
        Assert.Contains(wc.Staged, change => change.Path == "b.txt");
    }

    [Fact]
    public void SetData_SkipsFileThatWasAddedAndDeletedAgain()
    {
        var wc = CreateWorkingCopy();
        wc.SetData(new List<Change>
        {
            Raw(ChangeState.Added, ChangeState.Deleted, "gone.txt"),
        });

        Assert.Empty(wc.Unstaged);
        Assert.Empty(wc.Staged);
        Assert.Empty(wc.ActiveChangelist.Files);
    }

    [Fact]
    public void NewChange_AfterCreatingChangelist_GoesToActiveChangelist()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
        };
        wc.SetData(raw);

        wc.CreateChangelist();
        Assert.Equal(2, wc.Changelists.Count);
        Assert.Empty(wc.ActiveChangelist.Files);

        raw.Add(Raw(ChangeState.None, ChangeState.Modified, "b.txt"));
        wc.SetData(raw);

        Assert.Contains("b.txt", wc.ActiveChangelist.Files);
        Assert.DoesNotContain("b.txt", wc.Changelists[0].Files);
        Assert.Contains("a.txt", wc.Changelists[0].Files);
    }

    [Fact]
    public void CreatingMultipleChangelists_GeneratesUniqueFallbackNames()
    {
        var wc = CreateWorkingCopy();

        wc.CreateChangelist();
        wc.CreateChangelist();
        wc.CreateChangelist();

        Assert.Equal(4, wc.Changelists.Count);
        Assert.Equal(4, wc.Changelists.Select(x => x.Name).Distinct().Count());
    }

    [Fact]
    public void MoveAndRename_KeepsFileInItsChangelist()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        };
        wc.SetData(raw);
        var original = wc.Changelists[0];
        wc.CreateChangelist();
        var active = wc.ActiveChangelist;

        wc.MoveChangesToChangelist(new List<Change> { raw[1] }, active);

        Assert.Contains("b.txt", active.Files);
        Assert.DoesNotContain("b.txt", original.Files);

        raw.RemoveAt(1);
        raw.Add(Renamed("b.txt", "b2.txt"));
        wc.SetData(raw);

        Assert.Contains("b2.txt", active.Files);
        Assert.DoesNotContain("b.txt", active.Files);
        Assert.Contains("a.txt", original.Files);
    }

    [Fact]
    public void RemovingChangelist_MergesItsFilesIntoAnotherChangelist()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        };
        wc.SetData(raw);
        wc.CreateChangelist();
        wc.MoveChangesToChangelist(new List<Change> { raw[1] }, wc.ActiveChangelist);

        wc.RemoveChangelist();

        var remaining = Assert.Single(wc.Changelists);
        Assert.Contains("a.txt", remaining.Files);
        Assert.Contains("b.txt", remaining.Files);
    }

    [Fact]
    public void ChangelistState_SurvivesRepositoryReload()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        };
        wc.SetData(raw);
        wc.CreateChangelist();
        var activeId = wc.ActiveChangelist.Id;
        wc.MoveChangesToChangelist(new List<Change> { raw[1] }, wc.ActiveChangelist);
        wc.PersistChangelists();

        var reloaded = CreateWorkingCopy();

        Assert.Equal(2, reloaded.Changelists.Count);
        Assert.Equal(activeId, reloaded.ActiveChangelist.Id);
        Assert.Contains("b.txt", reloaded.ActiveChangelist.Files);
        Assert.Contains("a.txt", reloaded.Changelists.First(x => x.Id != activeId).Files);
    }

    [Fact]
    public void CheckedState_SurvivesRefreshWhenOtherFilesChange()
    {
        var wc = CreateWorkingCopy();
        var raw = new List<Change>
        {
            Raw(ChangeState.None, ChangeState.Modified, "a.txt"),
            Raw(ChangeState.None, ChangeState.Modified, "b.txt"),
        };
        wc.SetData(raw);
        wc.Unstaged.First(change => change.Path == "a.txt").IsChecked = false;

        raw.Add(Raw(ChangeState.None, ChangeState.Modified, "c.txt"));
        wc.SetData(raw);

        Assert.False(wc.Unstaged.First(change => change.Path == "a.txt").IsChecked);
        Assert.True(wc.Unstaged.First(change => change.Path == "c.txt").IsChecked);
        Assert.DoesNotContain(wc.Staged, change => change.Path == "a.txt");
    }

    [Fact]
    public void ConflictSnapshots_AreLoadedOnStartup()
    {
        var snapshot = new ConflictSnapshot()
        {
            Id = "snapshot-test",
            Path = "a.txt",
            Head = "deadbeef",
            CreatedAt = DateTime.Now.ToString("o"),
        };
        SourceGit.Commands.ConflictSnapshots.Save(_gitDir, snapshot);

        var wc = CreateWorkingCopy();

        Assert.True(wc.CanUndoMarkResolved);
    }

    [Fact]
    public void PartialSelection_TogglesHunksAndLines_AndIgnoresStaleDiffHashes()
    {
        var wc = CreateWorkingCopy();
        var diff = new TextDiff()
        {
            OldHash = "old",
            NewHash = "new",
        };
        diff.Lines.Add(new TextDiffLine(TextDiffLineType.Indicator, "@@ -1,2 +1,2 @@", [], 0, 0));
        diff.Lines.Add(new TextDiffLine(TextDiffLineType.Deleted, "old", [], 1, 0));
        diff.Lines.Add(new TextDiffLine(TextDiffLineType.Added, "new", [], 0, 1));
        var change = new Change { Path = "a.txt", WorkTree = ChangeState.Modified };

        Assert.True(wc.CanPartiallySelect(change));
        Assert.True(wc.GetPartialHunkSelection(change, diff, 0, 2));

        wc.TogglePartialHunk(change, diff, 0, 2);
        Assert.False(wc.GetPartialHunkSelection(change, diff, 0, 2));
        Assert.False(wc.IsPartialLineIncluded(change, diff, diff.Lines[1]));
        Assert.False(wc.IsPartialLineIncluded(change, diff, diff.Lines[2]));

        wc.TogglePartialLine(change, diff, diff.Lines[2]);
        Assert.True(wc.IsPartialLineIncluded(change, diff, diff.Lines[2]));
        Assert.Null(wc.GetPartialHunkSelection(change, diff, 0, 2));

        var changedDiff = new TextDiff()
        {
            OldHash = "old",
            NewHash = "newer",
        };
        changedDiff.Lines.Add(new TextDiffLine(TextDiffLineType.Indicator, "@@ -1,2 +1,2 @@", [], 0, 0));
        changedDiff.Lines.Add(new TextDiffLine(TextDiffLineType.Deleted, "old", [], 1, 0));
        changedDiff.Lines.Add(new TextDiffLine(TextDiffLineType.Added, "new", [], 0, 1));

        Assert.True(wc.GetPartialHunkSelection(change, changedDiff, 0, 2));
        Assert.True(wc.IsPartialLineIncluded(change, changedDiff, changedDiff.Lines[1]));
        Assert.True(wc.CanPartiallySelect(new Change { Path = "b.txt", WorkTree = ChangeState.Deleted }));
        Assert.False(wc.CanPartiallySelect(new Change { Path = "c.txt", WorkTree = ChangeState.Conflicted }));
    }

    [Fact]
    public async Task PartialCommitPlan_UsesExcludedLinesAndValidatesFileState()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\nthree\nfour\n");
        repo.CommitAll("init");
        repo.Write("a.txt", "one\nTWO\nthree\nFOUR\n");

        var model = new Repository(false, repo.Path, repo.GitDir);
        var wc = new WorkingCopy(model);
        var change = new Change { Path = "a.txt", WorkTree = ChangeState.Modified };
        var diff = await ReadDiffAsync(repo, change);
        var addedFour = diff.Lines.First(line => line.Type == TextDiffLineType.Added && line.Content == "FOUR");
        wc.TogglePartialLine(change, diff, addedFour);

        var plan = await PlanPartialCommitAsync(wc, new List<Change> { change });

        Assert.Null(plan.Error);
        Assert.Single(plan.Changes);
        Assert.Equal("one\nTWO\nthree\n", System.Text.Encoding.UTF8.GetString(plan.PartialContents["a.txt"]));
        Assert.Contains("a.txt", plan.PartialPaths);

        // Any later change to the file invalidates the stored hunk/line selection.
        repo.Write("a.txt", "one\nTWO\nthree\nFOUR!\n");
        var stale = await PlanPartialCommitAsync(wc, new List<Change> { change });
        Assert.NotNull(stale.Error);
        Assert.Empty(stale.Changes);
    }

    [Fact]
    public async Task PartialCommitPlan_SkipsFileWhenAllChangesAreExcluded()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("init");
        repo.Write("a.txt", "one\nTWO\n");

        var model = new Repository(false, repo.Path, repo.GitDir);
        var wc = new WorkingCopy(model);
        var change = new Change { Path = "a.txt", WorkTree = ChangeState.Modified };
        var diff = await ReadDiffAsync(repo, change);
        foreach (var line in diff.Lines.Where(line => line.Type == TextDiffLineType.Added || line.Type == TextDiffLineType.Deleted))
            wc.TogglePartialLine(change, diff, line);

        var plan = await PlanPartialCommitAsync(wc, new List<Change> { change });

        Assert.Null(plan.Error);
        Assert.Empty(plan.Changes);
        Assert.Empty(plan.PartialContents);
    }

    [Fact]
    public async Task PartialCommit_KeepsPartiallyCommittedFileInChangelist()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\nthree\nfour\n");
        repo.Write("b.txt", "base");
        repo.CommitAll("init");
        repo.Write("a.txt", "one\nTWO\nthree\nFOUR\n");
        repo.Write("b.txt", "B");

        var model = new Repository(false, repo.Path, repo.GitDir);
        var wc = new WorkingCopy(model);
        var rawA = new Change { Path = "a.txt" };
        rawA.Set(ChangeState.None, ChangeState.Modified);
        var rawB = new Change { Path = "b.txt" };
        rawB.Set(ChangeState.None, ChangeState.Modified);
        wc.SetData(new List<Change> { rawA, rawB });
        wc.CommitMessage = "partial commit";

        var changeA = wc.Unstaged.First(change => change.Path == "a.txt");
        var diffA = await ReadDiffAsync(repo, changeA);
        var addedFour = diffA.Lines.First(line => line.Type == TextDiffLineType.Added && line.Content == "FOUR");
        wc.TogglePartialLine(changeA, diffA, addedFour);

        var plan = await InvokePreparePlanAsync(wc, wc.Staged.ToList());
        var success = await InvokeCommitSelectedAsync(wc, plan);

        Assert.True(success);
        Assert.Equal("one\nTWO\nthree", repo.Git("show", "HEAD:a.txt"));
        Assert.Equal("B", repo.Git("show", "HEAD:b.txt"));
        Assert.Equal("one\nTWO\nthree\nFOUR\n", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Contains(" M a.txt", repo.StatusLines());
        Assert.DoesNotContain(repo.StatusLines(), line => line.EndsWith("b.txt"));

        Assert.Contains("a.txt", wc.ActiveChangelist.Files);
        Assert.DoesNotContain("b.txt", wc.ActiveChangelist.Files);
        Assert.Contains(wc.Staged, change => change.Path == "a.txt");
        Assert.DoesNotContain(wc.Staged, change => change.Path == "b.txt");
        Assert.True(wc.GetPartialHunkSelection(changeA, diffA, 0, diffA.Lines.Count - 1));
    }

    [Fact]
    public async Task PartialCommitPlan_SupportsDeletedFiles()
    {
        using var repo = new TestRepo();
        repo.Write("del.txt", "one\ntwo\nthree\n");
        repo.CommitAll("init");
        repo.Delete("del.txt");

        var model = new Repository(false, repo.Path, repo.GitDir);
        var wc = new WorkingCopy(model);
        var change = new Change { Path = "del.txt", WorkTree = ChangeState.Deleted };
        var diff = await ReadDiffAsync(repo, change);
        var deletedTwo = diff.Lines.First(line => line.Type == TextDiffLineType.Deleted && line.Content == "two");
        wc.TogglePartialLine(change, diff, deletedTwo);

        var plan = await PlanPartialCommitAsync(wc, new List<Change> { change });

        Assert.Null(plan.Error);
        Assert.Single(plan.Changes);
        Assert.Equal("two\n", System.Text.Encoding.UTF8.GetString(plan.PartialContents["del.txt"]));
        Assert.Contains("del.txt", plan.PartialPaths);
    }

    private static async Task<TextDiff> ReadDiffAsync(TestRepo repo, Change change)
    {
        var result = await new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync();
        Assert.NotNull(result.TextDiff);
        return result.TextDiff;
    }

    private static async Task<(string Error, List<Change> Changes, Dictionary<string, byte[]> PartialContents, HashSet<string> PartialPaths)> PlanPartialCommitAsync(WorkingCopy wc, List<Change> selected)
    {
        var plan = await InvokePreparePlanAsync(wc, selected);
        var planType = plan.GetType();
        return (
            (string)planType.GetProperty("Error").GetValue(plan),
            (List<Change>)planType.GetProperty("Changes").GetValue(plan),
            (Dictionary<string, byte[]>)planType.GetProperty("PartialContents").GetValue(plan),
            (HashSet<string>)planType.GetProperty("PartialPaths").GetValue(plan));
    }

    private static async Task<object> InvokePreparePlanAsync(WorkingCopy wc, List<Change> selected)
    {
        var method = typeof(WorkingCopy).GetMethod("PrepareCommitPlanAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var task = (Task)method.Invoke(wc, new object[] { selected });
        await task;
        return task.GetType().GetProperty("Result").GetValue(task);
    }

    private static async Task<bool> InvokeCommitSelectedAsync(WorkingCopy wc, object plan)
    {
        var method = typeof(WorkingCopy).GetMethod("CommitSelectedAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var task = (Task<bool>)method.Invoke(wc, new object[] { plan, null });
        return await task;
    }

    private WorkingCopy CreateWorkingCopy()
    {
        var repo = new Repository(false, _repoPath, _gitDir);
        return new WorkingCopy(repo);
    }

    private static Change Raw(ChangeState index, ChangeState workTree, string path)
    {
        var change = new Change { Path = path };
        change.Set(index, workTree);
        return change;
    }

    private static Change Renamed(string oldPath, string newPath)
    {
        var change = new Change { Path = oldPath + " -> " + newPath };
        change.Set(ChangeState.Renamed);
        return change;
    }
}
