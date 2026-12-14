using SourceGit.Commands;

namespace SourceGit.Tests;

public class SmartCheckoutTests
{
    [Fact]
    public async Task FailedCheckout_RestoresStashedLocalChanges()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.CommitAll("init");
        var initialBranch = repo.Git("branch", "--show-current");
        repo.Write("a.txt", "local");

        var success = await SmartCheckout.RunAsync(
            repo.Path,
            "SMART_CHECKOUT_TEST",
            () => new Checkout(repo.Path).BranchAsync("does-not-exist", false));

        Assert.False(success);
        Assert.Equal(initialBranch, repo.Git("branch", "--show-current"));
        Assert.Equal("local", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Contains(" M a.txt", repo.StatusLines());
        Assert.Equal(string.Empty, repo.Git("stash", "list"));
    }

    [Fact]
    public async Task SuccessfulCheckout_ReappliesLocalChangesAndLeavesNoStash()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.CommitAll("init");
        repo.Git("branch", "feature");
        repo.Write("a.txt", "local");

        var success = await SmartCheckout.RunAsync(
            repo.Path,
            "SMART_CHECKOUT_TEST",
            () => new Checkout(repo.Path).BranchAsync("feature", false));

        Assert.True(success);
        Assert.Equal("feature", repo.Git("branch", "--show-current"));
        Assert.Equal("local", File.ReadAllText(Path.Combine(repo.Path, "a.txt")));
        Assert.Contains(" M a.txt", repo.StatusLines());
        Assert.Equal(string.Empty, repo.Git("stash", "list"));
    }
}
