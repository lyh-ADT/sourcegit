namespace SourceGit.Commands
{
    public class CheckoutConflict : Command
    {
        public CheckoutConflict(string repo, string path)
        {
            WorkingDirectory = repo;
            Context = repo;
            Args = $"checkout --merge -- {path.Quoted()}";
        }
    }
}
