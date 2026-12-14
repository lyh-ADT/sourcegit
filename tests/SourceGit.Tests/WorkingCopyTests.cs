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
