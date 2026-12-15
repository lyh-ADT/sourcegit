using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public static class QueryBlobContent
    {
        public static async Task<byte[]> RunAsync(string repo, string revision, string file)
        {
            var starter = new ProcessStartInfo();
            starter.WorkingDirectory = repo;
            starter.FileName = Native.OS.GitExecutable;
            starter.Arguments = $"show {revision}:{file.Quoted()}";
            starter.UseShellExecute = false;
            starter.CreateNoWindow = true;
            starter.WindowStyle = ProcessWindowStyle.Hidden;
            starter.RedirectStandardOutput = true;
            starter.RedirectStandardError = true;

            using var proc = Process.Start(starter)!;
            using var output = new MemoryStream();
            var read = proc.StandardOutput.BaseStream.CopyToAsync(output);
            var err = proc.StandardError.ReadToEndAsync();
            await read.ConfigureAwait(false);
            await err.ConfigureAwait(false);
            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0 ? output.ToArray() : null;
        }
    }
}
