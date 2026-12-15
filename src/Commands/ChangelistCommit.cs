using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>
    ///     Commits the selected files through a temporary index. The real index is only
    ///     updated for the committed paths afterwards, so unrelated staged changes remain
    ///     untouched. This is the core of the checkbox/changelist commit workflow.
    /// </summary>
    public static class ChangelistCommit
    {
        public static List<string> GetPaths(IReadOnlyList<Models.Change> changes)
        {
            var paths = new List<string>();
            foreach (var change in changes)
            {
                if (!paths.Contains(change.Path))
                    paths.Add(change.Path);
                if (!string.IsNullOrEmpty(change.OriginalPath) && !paths.Contains(change.OriginalPath))
                    paths.Add(change.OriginalPath);
            }

            return paths;
        }

        public static async Task<bool> CommitAsync(string repo, IReadOnlyList<Models.Change> changes, string message, bool signOff, bool noVerify, bool amend, bool resetAuthor, Models.ICommandLog log = null, IReadOnlyDictionary<string, byte[]> partialContents = null)
        {
            var paths = GetPaths(changes);
            var indexFile = Path.Combine(Path.GetTempPath(), $"sourcegit-index-{Guid.NewGuid():N}");
            var pathSpecFile = string.Empty;
            const string INDEX_ENV = "GIT_INDEX_FILE";

            try
            {
                var head = await new QuerySingleCommit(repo, "HEAD").GetResultAsync();

                var readTree = new ReadTree(repo, head == null);
                readTree.EnvironmentVariables[INDEX_ENV] = indexFile;
                if (!await readTree.Use(log).ExecAsync())
                    return false;

                if (paths.Count > 0)
                {
                    pathSpecFile = Path.GetTempFileName();
                    await File.WriteAllLinesAsync(pathSpecFile, paths);

                    var add = new Add(repo, pathSpecFile);
                    add.EnvironmentVariables[INDEX_ENV] = indexFile;
                    if (!await add.Use(log).ExecAsync())
                        return false;
                }

                // Replace the blobs of files with hunk/line-level selections after the full
                // worktree content has been staged into the temporary index.
                if (partialContents is { Count: > 0 })
                {
                    foreach (var entry in partialContents)
                    {
                        var queryMode = new QueryIndexEntryMode(repo, entry.Key);
                        queryMode.EnvironmentVariables[INDEX_ENV] = indexFile;
                        var mode = await queryMode.Use(log).GetResultAsync();
                        if (string.IsNullOrEmpty(mode))
                        {
                            // Partially committing a deleted file removes it from the temporary
                            // index during the full-file add. Recreate the index entry from HEAD.
                            mode = await new QueryTreeEntryMode(repo, entry.Key).Use(log).GetResultAsync();
                        }
                        if (string.IsNullOrEmpty(mode))
                            return false;

                        var tmpFile = Path.GetTempFileName();
                        try
                        {
                            await File.WriteAllBytesAsync(tmpFile, entry.Value);
                            var hash = await new HashObject(repo, tmpFile).Use(log).GetResultAsync();
                            if (string.IsNullOrEmpty(hash))
                                return false;

                            var update = new Command()
                            {
                                WorkingDirectory = repo,
                                Context = repo,
                                Args = $"update-index --add --cacheinfo {mode} {hash} {entry.Key.Quoted()}",
                            };
                            update.EnvironmentVariables[INDEX_ENV] = indexFile;
                            if (!await update.Use(log).ExecAsync())
                                return false;
                        }
                        finally
                        {
                            if (File.Exists(tmpFile))
                                File.Delete(tmpFile);
                        }
                    }
                }

                var commit = new Commit(repo, message, signOff, noVerify, amend, resetAuthor);
                commit.EnvironmentVariables[INDEX_ENV] = indexFile;
                var succ = await commit.Use(log).RunAsync();
                if (!succ)
                    return false;

                // The real index was intentionally left untouched during the commit. Only
                // update the committed paths so that unrelated staged/unstaged changes stay
                // exactly as they were.
                if (paths.Count > 0)
                {
                    var resetSpecFile = Path.GetTempFileName();
                    await File.WriteAllLinesAsync(resetSpecFile, paths);
                    await new Reset(repo, resetSpecFile).Use(log).ExecAsync();
                    File.Delete(resetSpecFile);
                }

                return true;
            }
            finally
            {
                if (!string.IsNullOrEmpty(pathSpecFile) && File.Exists(pathSpecFile))
                    File.Delete(pathSpecFile);

                if (File.Exists(indexFile))
                    File.Delete(indexFile);
            }
        }
    }
}
