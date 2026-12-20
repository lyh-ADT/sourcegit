using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class CommandLog : ObservableObject, Models.ICommandLog
    {
        public string Name
        {
            get;
            private set;
        }

        public DateTime StartTime
        {
            get;
        } = DateTime.Now;

        public DateTime EndTime
        {
            get;
            private set;
        } = DateTime.Now;

        public bool IsComplete
        {
            get;
            private set;
        } = false;

        public string Content
        {
            get
            {
                return IsComplete ? _content : _builder.ToString();
            }
        }

        public CommandLog(string name)
        {
            Name = name;
        }

        public void Subscribe(Models.ICommandLogReceiver receiver)
        {
            _receivers.Add(receiver);
        }

        public void Unsubscribe(Models.ICommandLogReceiver receiver)
        {
            _receivers.Remove(receiver);
        }

        public void AppendLine(string line = null)
        {
            // Git can emit thousands of lines (progress, verbose fetch, custom actions). Doing a
            // synchronous UI dispatch for every line both blocked the output-reading threads and
            // spent all CPU appending one line at a time to the log TextEditor. Collect lines and
            // hand them to the UI in batches instead.
            lock (_pendingLock)
            {
                // Always use LF here. Git output on Windows contains CRLF; mixing the host
                // Environment.NewLine with the line prefixes used by the log viewer produced
                // extra blank lines and made batched UI updates look wrong.
                _pending.Append(line ?? string.Empty).Append('\n');
                if (_pendingFlushScheduled)
                    return;

                _pendingFlushScheduled = true;
            }

            Dispatcher.UIThread.Post(FlushPending);
        }

        private void FlushPending()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(FlushPending);
                return;
            }

            string batch;
            lock (_pendingLock)
            {
                batch = _pending.ToString();
                _pending.Clear();
                _pendingFlushScheduled = false;
            }

            if (IsComplete || batch.Length == 0)
                return;

            if (_builder != null)
                _builder.Append(batch);
            else
                _content = $"{_content}{batch}";

            // Receivers accept a chunk that may contain multiple lines. This keeps the log
            // viewer and progress popup down to one UI update per batch instead of one per line.
            foreach (var receiver in _receivers)
                receiver.OnReceiveCommandLog(batch);
        }

        public void Complete()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                try
                {
                    Dispatcher.UIThread.Invoke(Complete);
                }
                catch (TaskCanceledException)
                {
                    // Pending UI updates are canceled when the application exits.
                }

                return;
            }

            // Flush any lines still queued before closing the log.
            FlushPending();

            IsComplete = true;
            EndTime = DateTime.Now;

            _content = _builder.ToString();
            _builder.Clear();
            _receivers.Clear();
            _builder = null;

            OnPropertyChanged(nameof(IsComplete));
        }

        private string _content = string.Empty;
        private StringBuilder _builder = new StringBuilder();
        private List<Models.ICommandLogReceiver> _receivers = new List<Models.ICommandLogReceiver>();
        private readonly object _pendingLock = new object();
        private readonly StringBuilder _pending = new StringBuilder();
        private bool _pendingFlushScheduled = false;
    }
}
