using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class QueryIndexEntryMode : Command
    {
        public QueryIndexEntryMode(string repo, string path)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = $"ls-files --stage -z -- {path.Quoted()}";
        }

        public async Task<string> GetResultAsync()
        {
            var rs = await ReadToEndAsync().ConfigureAwait(false);
            if (!rs.IsSuccess || string.IsNullOrEmpty(rs.StdOut))
                return string.Empty;

            foreach (var record in rs.StdOut.Split('\0', System.StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = record.IndexOf('\t');
                if (tab <= 0)
                    continue;

                var meta = record.Substring(0, tab).Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                if (meta.Length >= 3)
                    return meta[0];
            }

            return string.Empty;
        }
    }
}
