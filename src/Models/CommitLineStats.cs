namespace SourceGit.Models
{
    public class CommitLineStats
    {
        public int AddedLines { get; set; }
        public int DeletedLines { get; set; }
        public int TotalLines => AddedLines + DeletedLines;
    }
}
