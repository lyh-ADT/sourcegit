using Avalonia.Input;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class PushToNewBranch : ChromelessWindow
    {
        public string Result { get; private set; } = string.Empty;

        public PushToNewBranch()
        {
            CloseOnESC = true;
            InitializeComponent();
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            TxtName.Focus(NavigationMethod.Directional);
        }

        private void OnSure(object _1, RoutedEventArgs _2)
        {
            if (DataContext is ViewModels.PushToNewBranch { HasErrors: false } vm && vm.Check())
            {
                Result = vm.BranchName;
                Close(vm.BranchName);
            }
        }

        private void OnCancel(object _1, RoutedEventArgs _2)
        {
            Result = string.Empty;
            Close(string.Empty);
        }
    }
}
