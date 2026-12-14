using System;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>
    ///     "Stash and reapply" checkout helper. If the checkout step fails after the local
    ///     changes were stashed, the stash is applied back so the working tree is restored
    ///     instead of leaving the user's changes only in the stash list.
    /// </summary>
    public static class SmartCheckout
    {
        public static async Task<bool> RunAsync(string repo, string stashMessage, Func<Task<bool>> checkoutAsync, Func<Task> beforeReapplyAsync = null, Models.ICommandLog log = null)
        {
            var changes = await new CountLocalChanges(repo, false).GetResultAsync();
            var stashed = false;

            if (changes > 0)
            {
                stashed = await new Stash(repo).Use(log).PushAsync(stashMessage, false);
                if (!stashed)
                    return false;
            }

            bool succ;
            try
            {
                succ = await checkoutAsync();
                if (!succ)
                {
                    if (stashed)
                        await new Stash(repo).Use(log).PopAsync("stash@{0}");

                    return false;
                }

                if (beforeReapplyAsync != null)
                    await beforeReapplyAsync();
            }
            catch
            {
                if (stashed)
                    await new Stash(repo).Use(log).PopAsync("stash@{0}");

                throw;
            }

            if (stashed)
                await new Stash(repo).Use(log).PopAsync("stash@{0}");

            return true;
        }
    }
}
