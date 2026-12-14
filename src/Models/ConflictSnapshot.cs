using System.Collections.Generic;

namespace SourceGit.Models
{
    public class ConflictSnapshotStage
    {
        public string Path { get; set; } = string.Empty;
        public string Mode { get; set; } = string.Empty;
        public string ObjectId { get; set; } = string.Empty;
        public int Stage { get; set; }
    }

    public class ConflictSnapshot
    {
        public string Id { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Head { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public bool ContentExists { get; set; }
        public byte[] Content { get; set; } = [];
        public List<ConflictSnapshotStage> Stages { get; set; } = [];
    }
}
