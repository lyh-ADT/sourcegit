using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class ConfirmEmptyCommit : ChromelessWindow
    {
        public Models.ConfirmEmptyCommitResult Result { get; private set; } = Models.ConfirmEmptyCommitResult.Cancel;

        public ConfirmEmptyCommit()
        {
            InitializeComponent();
        }

        private void StageSelectedThenCommit(object _1, RoutedEventArgs _2)
        {
            Result = Models.ConfirmEmptyCommitResult.StageSelectedAndCommit;
            Close(Models.ConfirmEmptyCommitResult.StageSelectedAndCommit);
        }

        private void StageAllThenCommit(object _1, RoutedEventArgs _2)
        {
            Result = Models.ConfirmEmptyCommitResult.StageAllAndCommit;
            Close(Models.ConfirmEmptyCommitResult.StageAllAndCommit);
        }

        private void Continue(object _1, RoutedEventArgs _2)
        {
            Result = Models.ConfirmEmptyCommitResult.CreateEmptyCommit;
            Close(Models.ConfirmEmptyCommitResult.CreateEmptyCommit);
        }

        private void CloseWindow(object _1, RoutedEventArgs _2)
        {
            Result = Models.ConfirmEmptyCommitResult.Cancel;
            Close(Models.ConfirmEmptyCommitResult.Cancel);
        }
    }
}
