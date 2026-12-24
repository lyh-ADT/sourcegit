using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SourceGit.Models;
using SourceGit.Views;

namespace SourceGit.Tests;

public class ModelessDialogTests
{
    [AvaloniaFact]
    public async Task ConfirmDialog_ShowsWithoutBlockingOwner_AndReturnsResult()
    {
        var owner = new Window { Width = 400, Height = 300 };
        owner.Show();
        Dispatcher.UIThread.RunJobs();

        var dialog = new Confirm();
        dialog.SetData("Confirm?", ConfirmButtonType.OkCancel);

        var resultTask = dialog.ShowModelessDialogAsync(owner, () => dialog.Result);
        Dispatcher.UIThread.RunJobs();

        Assert.True(dialog.IsVisible);
        Assert.False(dialog.IsDialog);
        Assert.True(owner.IsEnabled);

        dialog.FindControl<Button>("BtnYes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(await resultTask);
        owner.Close();
    }
}
