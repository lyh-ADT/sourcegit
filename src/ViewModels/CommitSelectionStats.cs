using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class CommitSelectionStats : ObservableObject
    {
        public int Count
        {
            get => _count;
            private set
            {
                if (SetProperty(ref _count, value))
                    OnPropertyChanged(nameof(IsShown));
            }
        }

        public int AddedLines
        {
            get => _added;
            private set
            {
                if (SetProperty(ref _added, value))
                    OnPropertyChanged(nameof(TotalLines));
            }
        }

        public int DeletedLines
        {
            get => _deleted;
            private set
            {
                if (SetProperty(ref _deleted, value))
                    OnPropertyChanged(nameof(TotalLines));
            }
        }

        public int TotalLines => _added + _deleted;

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                    OnPropertyChanged(nameof(IsShown));
            }
        }

        public bool IsReady
        {
            get => _isReady;
            private set
            {
                if (SetProperty(ref _isReady, value))
                    OnPropertyChanged(nameof(IsShown));
            }
        }

        public bool IsShown => _count > 0 && (_isLoading || _isReady);

        public void Reset()
        {
            Count = 0;
            AddedLines = 0;
            DeletedLines = 0;
            IsLoading = false;
            IsReady = false;
        }

        public void Prepare(int count)
        {
            Count = count;
            AddedLines = 0;
            DeletedLines = 0;
            IsLoading = true;
            IsReady = false;
        }

        public void SetResult(int addedLines, int deletedLines)
        {
            AddedLines = addedLines;
            DeletedLines = deletedLines;
            IsLoading = false;
            IsReady = true;
        }

        public void Fail()
        {
            IsLoading = false;
            IsReady = false;
        }

        private int _count = 0;
        private int _added = 0;
        private int _deleted = 0;
        private bool _isLoading = false;
        private bool _isReady = false;
    }
}
