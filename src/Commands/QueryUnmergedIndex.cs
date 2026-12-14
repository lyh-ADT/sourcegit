using System.Collections.Generic;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class QueryUnmergedIndex : Command
    {
        public QueryUnmergedIndex(string repo)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = "ls-files -u -z";
        }

        public async Task<List<Models.ConflictSnapshotStage>> GetResultAsync()
        {
            var stages = new List<Models.ConflictSnapshotStage>();
            var rs = await ReadToEndAsync().ConfigureAwait(false);
            if (!rs.IsSuccess || string.IsNullOrEmpty(rs.StdOut))
                return stages;

            foreach (var record in rs.StdOut.Split('\0', System.StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = record.IndexOf('\t');
                if (tab <= 0)
                    continue;

                var meta = record.Substring(0, tab).Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                if (meta.Length < 3 || !int.TryParse(meta[2], out var stage))
                    continue;

                stages.Add(new Models.ConflictSnapshotStage()
                {
                    Path = record.Substring(tab + 1),
                    Mode = meta[0],
                    ObjectId = meta[1],
                    Stage = stage,
                });
            }

            return stages;
        }
    }
}
