using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class QueryCommitLineStats : Command
    {
        private const int MaxCommitsPerQuery = 100;

        public QueryCommitLineStats(string repo, IReadOnlyList<string> commits)
        {
            WorkingDirectory = repo;
            Context = repo;

            var builder = new StringBuilder("show --numstat --format=@@%H ");
            for (var i = 0; i < commits.Count; i++)
                builder.Append(commits[i]).Append(' ');
            Args = builder.ToString();
        }

        public static async Task<Dictionary<string, Models.CommitLineStats>> RunAsync(string repo, IReadOnlyList<string> commits, CancellationToken cancellationToken = default)
        {
            var result = new Dictionary<string, Models.CommitLineStats>(StringComparer.Ordinal);
            for (var offset = 0; offset < commits.Count; offset += MaxCommitsPerQuery)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var count = Math.Min(MaxCommitsPerQuery, commits.Count - offset);
                var chunk = new List<string>(count);
                for (var i = 0; i < count; i++)
                    chunk.Add(commits[offset + i]);

                var command = new QueryCommitLineStats(repo, chunk) { CancellationToken = cancellationToken };
                var stats = await command.ReadAsync().ConfigureAwait(false);
                foreach (var pair in stats)
                    result[pair.Key] = pair.Value;

                // A commit may not produce a numstat section (for example an empty
                // commit or a merge with no first-parent changes). Treat it as zero.
                for (var i = 0; i < chunk.Count; i++)
                {
                    if (!result.ContainsKey(chunk[i]))
                        result[chunk[i]] = new Models.CommitLineStats();
                }
            }

            return result;
        }

        public async Task<Dictionary<string, Models.CommitLineStats>> ReadAsync()
        {
            var rs = await ReadToEndAsync().ConfigureAwait(false);
            if (!rs.IsSuccess)
                throw new InvalidOperationException(rs.StdErr);

            if (RustSidecar.IsEnabled)
            {
                var parsed = await RustSidecar.TryParseNumstatAsync(Encoding.UTF8.GetBytes(rs.StdOut), CancellationToken).ConfigureAwait(false);
                if (parsed != null)
                    return parsed;
            }

            return Parse(rs.StdOut);
        }

        private static Dictionary<string, Models.CommitLineStats> Parse(string output)
        {
            var result = new Dictionary<string, Models.CommitLineStats>(StringComparer.Ordinal);
            using var reader = new StringReader(output);
            Models.CommitLineStats current = null;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("@@", StringComparison.Ordinal))
                {
                    var sha = line.Substring(2).Trim();
                    current = sha.Length > 0 ? new Models.CommitLineStats() : null;
                    if (current != null)
                        result[sha] = current;
                    continue;
                }

                if (current == null || line.Length == 0)
                    continue;

                var parts = line.Split('\t');
                if (parts.Length < 3)
                    continue;

                if (int.TryParse(parts[0], out var added) && int.TryParse(parts[1], out var deleted))
                {
                    current.AddedLines += added;
                    current.DeletedLines += deleted;
                }
            }

            return result;
        }
    }
}
