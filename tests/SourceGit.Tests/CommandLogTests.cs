using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SourceGit.Models;
using SourceGit.ViewModels;

namespace SourceGit.Tests;

public class CommandLogTests
{
    private sealed class Receiver : ICommandLogReceiver
    {
        public int Calls { get; private set; }
        public string Text { get; private set; } = string.Empty;

        public void OnReceiveCommandLog(string data)
        {
            Calls++;
            Text += data;
        }
    }

    [AvaloniaFact]
    public void AppendLine_BatchesUiUpdates_AndCompleteFlushesTheRest()
    {
        var log = new CommandLog("batch test");
        var receiver = new Receiver();
        log.Subscribe(receiver);

        var expected = new System.Text.StringBuilder();
        for (var i = 0; i < 2000; i++)
        {
            log.AppendLine($"line {i}");
            expected.Append($"line {i}\n");
        }

        // Lines are queued without one UI dispatch per line.
        Assert.Equal(0, receiver.Calls);

        log.Complete();
        Dispatcher.UIThread.RunJobs();

        Assert.True(receiver.Calls > 0);
        Assert.True(receiver.Calls < 2000);
        Assert.Equal(expected.ToString(), receiver.Text);
        Assert.Equal(expected.ToString(), log.Content);
    }

    [Fact]
    public void Popup_ReceivesBatchedLog_AndUsesLastNonEmptyLine()
    {
        var popup = new Popup();
        popup.OnReceiveCommandLog("first line\r\nsecond line\r\n\r\n");
        Assert.Equal("second line", popup.ProgressDescription);
    }
}
