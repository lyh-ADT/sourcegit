using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.Models
{
    public class Changelist : ObservableObject
    {
        public string Id { get; set; } = string.Empty;

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public List<string> Files { get; set; } = new List<string>();

        private string _name = "Changes";
    }
}
