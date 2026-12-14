using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    public class Checkout : Popup
    {
        public string BranchName
        {
            get => _branch.Name;
        }

        public bool HasLocalChanges
        {
            get => _repo.LocalChangesCount > 0;
        }

        public Models.DealWithLocalChanges DealWithLocalChanges
        {
            get;
            set;
        }

        public Checkout(Repository repo, Models.Branch branch)
        {
            _repo = repo;
            _branch = branch;

            DealWithLocalChanges = Preferences.Instance.UseStashAndReapplyByDefault ?
                Models.DealWithLocalChanges.StashAndReapply :
                Models.DealWithLocalChanges.DoNothing;
        }

        public override async Task<bool> Sure()
        {
            using var lockWatcher = _repo.LockWatcher();
            var branchName = BranchName;
            ProgressDescription = $"Checkout '{branchName}' ...";

            var log = _repo.CreateLog($"Checkout '{branchName}'");
            Use(log);

            if (_repo.CurrentBranch is { IsDetachedHead: true })
            {
                var refs = await new Commands.QueryRefsContainsCommit(_repo.FullPath, _repo.CurrentBranch.Head).GetResultAsync();
                if (refs.Count == 0)
                {
                    var msg = App.Text("Checkout.WarnLostCommits");
                    var shouldContinue = await App.AskConfirmAsync(msg);
                    if (!shouldContinue)
                        return true;
                }
            }

            var succ = false;

            if (DealWithLocalChanges == Models.DealWithLocalChanges.DoNothing)
            {
                succ = await new Commands.Checkout(_repo.FullPath)
                    .Use(log)
                    .BranchAsync(branchName, false);
            }
            else if (DealWithLocalChanges == Models.DealWithLocalChanges.StashAndReapply)
            {
                succ = await Commands.SmartCheckout.RunAsync(
                    _repo.FullPath,
                    "CHECKOUT_AUTO_STASH",
                    () => new Commands.Checkout(_repo.FullPath).Use(log).BranchAsync(branchName, false),
                    () => _repo.AutoUpdateSubmodulesAsync(log),
                    log);
            }
            else
            {
                succ = await new Commands.Checkout(_repo.FullPath)
                    .Use(log)
                    .BranchAsync(branchName, true);
            }

            if (succ)
            {
                if (DealWithLocalChanges != Models.DealWithLocalChanges.StashAndReapply)
                    await _repo.AutoUpdateSubmodulesAsync(log);

                _repo.RefreshAfterCheckoutBranch(_branch);
            }
            else
            {
                _repo.MarkWorkingCopyDirtyManually();
            }

            log.Complete();
            return succ;
        }

        private readonly Repository _repo = null;
        private readonly Models.Branch _branch = null;
    }
}
