using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class HashObject : Command
    {
        public HashObject(string repo, string file)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = $"hash-object -w -- {file.Quoted()}";
        }

        public async Task<string> GetResultAsync()
        {
            var rs = await ReadToEndAsync().ConfigureAwait(false);
            return rs.IsSuccess ? rs.StdOut.Trim() : string.Empty;
        }
    }
}
