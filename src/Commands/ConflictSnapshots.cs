using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public enum ConflictRestoreResult
    {
        Success,
        Failed,
        Stale,
    }

    public static class ConflictSnapshots
    {
        public static string GetDirectory(string gitDir)
        {
            return Path.Combine(gitDir, "sourcegit", "conflict-snapshots");
        }

        public static List<Models.ConflictSnapshot> LoadAll(string gitDir)
        {
            var directory = GetDirectory(gitDir);
            var snapshots = new List<Models.ConflictSnapshot>();
            if (!Directory.Exists(directory))
                return snapshots;

            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                try
                {
                    using var stream = File.OpenRead(file);
                    var snapshot = JsonSerializer.Deserialize(stream, JsonCodeGen.Default.ConflictSnapshot);
                    if (snapshot != null && !string.IsNullOrEmpty(snapshot.Id) && !string.IsNullOrEmpty(snapshot.Path))
                        snapshots.Add(snapshot);
                }
                catch
                {
                    // Ignore broken snapshot files; they don't affect the working tree.
                }
            }

            return snapshots;
        }

        public static void Save(string gitDir, Models.ConflictSnapshot snapshot)
        {
            var directory = GetDirectory(gitDir);
            Directory.CreateDirectory(directory);
            var tmpFile = Path.Combine(directory, snapshot.Id + ".json.tmp");
            var finalFile = Path.Combine(directory, snapshot.Id + ".json");

            using (var stream = File.Create(tmpFile))
                JsonSerializer.Serialize(stream, snapshot, JsonCodeGen.Default.ConflictSnapshot);

            File.Move(tmpFile, finalFile, true);
        }

        public static void Delete(string gitDir, Models.ConflictSnapshot snapshot)
        {
            if (snapshot == null || string.IsNullOrEmpty(snapshot.Id))
                return;

            var file = Path.Combine(GetDirectory(gitDir), snapshot.Id + ".json");
            if (File.Exists(file))
                File.Delete(file);
        }

        public static async Task<Models.ConflictSnapshot> CaptureAsync(string repo, string path, Models.ICommandLog log = null)
        {
            var head = await new QuerySingleCommit(repo, "HEAD").GetResultAsync();
            var stages = await new QueryUnmergedIndex(repo).GetResultAsync();
            var fullPath = Path.Combine(repo, path);
            var exists = File.Exists(fullPath);

            return new Models.ConflictSnapshot()
            {
                Id = Guid.NewGuid().ToString("N"),
                Path = path,
                Head = head?.SHA ?? string.Empty,
                CreatedAt = DateTime.Now.ToString("o"),
                ContentExists = exists,
                Content = exists ? await File.ReadAllBytesAsync(fullPath) : [],
                Stages = stages.Where(stage => stage.Path.Equals(path, StringComparison.Ordinal)).ToList(),
            };
        }

        public static async Task<ConflictRestoreResult> RestoreAsync(string repo, Models.ConflictSnapshot snapshot, Models.ICommandLog log = null)
        {
            var head = await new QuerySingleCommit(repo, "HEAD").GetResultAsync();
            if (head == null || !head.SHA.Equals(snapshot.Head, StringComparison.Ordinal))
                return ConflictRestoreResult.Stale;

            var fullPath = Path.Combine(repo, snapshot.Path);
            var currentExists = File.Exists(fullPath);
            var currentContent = currentExists ? await File.ReadAllBytesAsync(fullPath) : null;

            try
            {
                var checkout = new CheckoutConflict(repo, snapshot.Path);
                checkout.Use(log);
                if (!await checkout.ExecAsync())
                    return ConflictRestoreResult.Failed;

                // Restore the exact content that existed right before Undo. This keeps any
                // edits made after Mark Resolved instead of silently overwriting them.
                if (currentExists)
                    await File.WriteAllBytesAsync(fullPath, currentContent);
                else if (File.Exists(fullPath))
                    File.Delete(fullPath);

                return ConflictRestoreResult.Success;
            }
            catch
            {
                return ConflictRestoreResult.Failed;
            }
        }
    }
}
