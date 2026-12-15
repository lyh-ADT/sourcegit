using System.Collections.Generic;

namespace SourceGit.Models
{
    public class PartialSelection
    {
        public string OldHash { get; set; } = string.Empty;
        public string NewHash { get; set; } = string.Empty;
        public HashSet<int> ExcludedAdditions { get; } = new();
        public HashSet<int> ExcludedDeletions { get; } = new();

        public bool HasExclusions => ExcludedAdditions.Count > 0 || ExcludedDeletions.Count > 0;
    }
}
