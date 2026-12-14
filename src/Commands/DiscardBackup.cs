using System;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class DiscardBackupResult
    {
        public bool Success { get; init; }
        public bool Created { get; init; }
        public string Message { get; init; }
    }

    public static class DiscardBackup
    {
        public static async Task<DiscardBackupResult> CreateAsync(string repo, Models.ICommandLog log = null)
        {
            var message = $"SOURCEGIT_DISCARD_BACKUP {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            var push = new Stash(repo);
            push.Use(log);
            if (!await push.PushAllAsync(message))
            {
                return new DiscardBackupResult()
                {
                    Success = false,
                    Created = false,
                    Message = message,
                };
            }

            // Put everything back immediately. The stash entry remains as the backup.
            var apply = new Stash(repo);
            apply.Use(log);
            if (!await apply.ApplyAsync("stash@{0}", true))
            {
                return new DiscardBackupResult()
                {
                    Success = false,
                    Created = true,
                    Message = message,
                };
            }

            return new DiscardBackupResult()
            {
                Success = true,
                Created = true,
                Message = message,
            };
        }
    }
}
