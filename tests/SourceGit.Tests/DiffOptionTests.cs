using SourceGit.Models;

namespace SourceGit.Tests;

public class DiffOptionTests
{
    [Fact]
    public void Combined_TrackedChange_ComparesHeadWithWorkingTree()
    {
        var change = new Change { Path = "src/a.txt" };
        change.Set(ChangeState.None, ChangeState.Modified);

        var option = DiffOption.Combined(change);

        Assert.True(option.IsCombinedLocalChange);
        Assert.False(option.IsLocalChange);
        Assert.False(option.IsUnstaged);
        var args = option.ToString();
        Assert.Contains("HEAD", args);
        Assert.Contains("src/a.txt", args);
    }

    [Fact]
    public void Combined_StagedOnlyChange_StillComparesHeadWithWorkingTree()
    {
        var change = new Change { Path = "a.txt" };
        change.Set(ChangeState.Modified);

        var option = DiffOption.Combined(change);

        Assert.True(option.IsCombinedLocalChange);
        Assert.False(option.IsLocalChange);
        Assert.Contains("HEAD", option.ToString());
        Assert.Contains("a.txt", option.ToString());
    }

    [Fact]
    public void Combined_UntrackedChange_UsesNoIndexAgainstDevNull()
    {
        var change = new Change { Path = "new.txt" };
        change.Set(ChangeState.None, ChangeState.Untracked);

        var option = DiffOption.Combined(change);

        Assert.True(option.IsCombinedLocalChange);
        Assert.True(option.IsUnstaged);
        Assert.False(option.IsLocalChange);
        var args = option.ToString();
        Assert.Contains("--no-index", args);
        Assert.Contains("/dev/null", args);
        Assert.Contains("new.txt", args);
    }
}
