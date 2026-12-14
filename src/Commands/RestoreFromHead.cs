namespace SourceGit.Commands
{
    public class RestoreFromHead : Command
    {
        public RestoreFromHead(string repo, string pathspecFile)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = $"restore --source=HEAD --staged --worktree --recurse-submodules --pathspec-from-file={pathspecFile.Quoted()}";
        }
    }
}
