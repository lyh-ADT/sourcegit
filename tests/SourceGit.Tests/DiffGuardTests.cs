using System.Text;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class DiffGuardTests
{
    [Fact]
    public async Task LargeDiff_IsStoppedAtLimit_AndCanBeLoadedExplicitly()
    {
        using var repo = new TestRepo();
        repo.Write("base.txt", "base");
        repo.CommitAll("init");

        var line = new string('x', 80) + "\n";
        var builder = new StringBuilder(6 * 1024 * 1024);
        for (var i = 0; i < 70000; i++)
            builder.Append(line);
        repo.Write("huge.txt", builder.ToString());

        var change = new Change { Path = "huge.txt", WorkTree = ChangeState.Untracked };
        var option = DiffOption.Combined(change);

        var limited = await new Diff(repo.Path, option, 0, false, false).ReadAsync();
        Assert.True(limited.IsTooLarge);
        Assert.Null(limited.TextDiff);

        var unlimited = await new Diff(repo.Path, option, 0, false, false)
        {
            IgnoreSizeLimit = true,
        }.ReadAsync();
        Assert.False(unlimited.IsTooLarge);
        Assert.NotNull(unlimited.TextDiff);
        Assert.NotEmpty(unlimited.TextDiff.Lines);
    }
}
