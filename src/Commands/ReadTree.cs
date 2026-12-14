namespace SourceGit.Commands
{
    public class ReadTree : Command
    {
        public ReadTree(string repo, bool empty)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = empty ? "read-tree --empty" : "read-tree HEAD";
        }
    }
}
