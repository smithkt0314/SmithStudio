using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private readonly ConcurrentQueue<string> logQueue = new();
        private int queuedLogs, droppedLogs;
        private TextBox dockedLogText;
        private SplitContainer logSplit;
        private bool logCollapsed;
        private CheckBox logAutoScroll;
        private ILogger dockedLogger;
        private void EnqueueLog(string message)
        {
            if (IsDisposed) return;
            if (Interlocked.Increment(ref queuedLogs) > 1000)
            { Interlocked.Decrement(ref queuedLogs); Interlocked.Increment(ref droppedLogs); return; }
            if (message.Length > 8192) message = message[..8192] + "…";
            logQueue.Enqueue(message.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", Environment.NewLine) + Environment.NewLine);
        }
        private void InitializeLogPanel()
        {
            dockedLogText = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
                ScrollBars = ScrollBars.Both, Font = StudioUi.Monospace, AccessibleName = "Studio debug log", MaxLength = 0 };
            logAutoScroll = new CheckBox { Text = "Auto-scroll", Checked = true, AutoSize = true };
            var clear = new Button { Text = "Clear", AutoSize = true };
            var copy = new Button { Text = "Copy", AutoSize = true };
            var collapse = new Button { Text = "Collapse ▾", AutoSize = true };
            var bar = StudioUi.Row(StudioUi.Label("DEBUG LOG", true), logAutoScroll, clear, copy, collapse);
            var panel = new Panel { Dock = DockStyle.Fill }; panel.Controls.Add(dockedLogText); panel.Controls.Add(bar);
            StudioUi.Apply(panel); dockedLogText.Font = StudioUi.Monospace;
            dockedLogText.BackColor = StudioUi.Background; dockedLogText.ForeColor = StudioUi.Muted;
            logSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
                SplitterWidth = 6, BackColor = StudioUi.Background, Size = splitContainer1.Size, Panel1MinSize = 180, Panel2MinSize = 40, FixedPanel = FixedPanel.Panel2 };
            int place = Controls.GetChildIndex(splitContainer1);
            Controls.Remove(splitContainer1); logSplit.Panel1.Controls.Add(splitContainer1); logSplit.Panel2.Controls.Add(panel);
            Controls.Add(logSplit); Controls.SetChildIndex(logSplit, place);
            clear.Click += (_, _) => ClearDockedLog();
            copy.Click += (_, _) => { if (dockedLogText.TextLength > 0) { try { Clipboard.SetText(dockedLogText.SelectedText.Length > 0 ? dockedLogText.SelectedText : dockedLogText.Text); } catch (System.Runtime.InteropServices.ExternalException) { } } };
            collapse.Click += (_, _) =>
            {
                logCollapsed = !logCollapsed; dockedLogText.Visible = !logCollapsed;
                collapse.Text = logCollapsed ? "Expand ▴" : "Collapse ▾";
                ResizeLogPane();
            };
            void ResizeLogPane()
            {
                if (logSplit.Panel2Collapsed || logSplit.Height < 230) return;
                int bottom = logCollapsed ? bar.Height + 4 : Math.Min(200, logSplit.Height / 3);
                logSplit.SplitterDistance = Math.Clamp(logSplit.Height - bottom - logSplit.SplitterWidth,
                    logSplit.Panel1MinSize, Math.Max(logSplit.Panel1MinSize, logSplit.Height - logSplit.SplitterWidth - logSplit.Panel2MinSize));
            }
            Shown += (_, _) => ResizeLogPane();
            logSplit.Resize += (_, _) => { if (logCollapsed) ResizeLogPane(); };
            logSplit.Panel2Collapsed = !enableConsole.Checked;
            enableConsole.Text = "Show log panel"; clearConsoleToolStripMenuItem.Text = "Clear log panel";
            var flush = new System.Windows.Forms.Timer(components) { Interval = 120 };
            flush.Tick += (_, _) => FlushDockedLog(); flush.Start();
        }
        private void ClearDockedLog()
        {
            while (logQueue.TryDequeue(out _)) Interlocked.Decrement(ref queuedLogs);
            Interlocked.Exchange(ref droppedLogs, 0); dockedLogText?.Clear();
        }
        private void FlushDockedLog()
        {
            if (dockedLogText == null || dockedLogText.IsDisposed) return;
            var batch = new StringBuilder(); int count = 0;
            while (count++ < 80 && logQueue.TryDequeue(out var line)) { Interlocked.Decrement(ref queuedLogs); batch.Append(line); }
            int dropped = Interlocked.Exchange(ref droppedLogs, 0);
            if (dropped > 0) batch.AppendLine($"[Log] {dropped:N0} excess messages omitted.");
            if (batch.Length == 0) return;
            int selection = dockedLogText.SelectionStart, selectedLength = dockedLogText.SelectionLength;
            int removed = 0;
            if (dockedLogText.TextLength + batch.Length > 256 * 1024)
            {
                removed = Math.Max(dockedLogText.TextLength - 128 * 1024, 0);
                dockedLogText.Select(0, removed); dockedLogText.SelectedText = "";
            }
            // One bounded UI append per timer tick, independent of worker log frequency.
            if (batch.Length > 128 * 1024) batch.Remove(0, batch.Length - 128 * 1024);
            dockedLogText.AppendText(batch.ToString());
            if (logAutoScroll.Checked) { dockedLogText.SelectionStart = dockedLogText.TextLength; dockedLogText.ScrollToCaret(); }
            else dockedLogText.Select(Math.Max(0, selection - removed), Math.Min(selectedLength, Math.Max(0, dockedLogText.TextLength - Math.Max(0, selection - removed))));
        }
        private sealed class StudioLogSink : ILogger
        {
            private readonly Action<string> write;
            public StudioLogSink(Action<string> write) => this.write = write;
            public void Log(LoggerEvent type, string message) => write($"[{DateTime.Now:HH:mm:ss}] [{type}] {message}");
        }
        private sealed class StudioConsoleWriter : TextWriter
        {
            private readonly Action<string> write;
            private readonly StringBuilder line = new();
            private readonly object gate = new();
            public StudioConsoleWriter(Action<string> write) => this.write = write;
            public override Encoding Encoding => Encoding.UTF8;
            public override void Write(char value)
            {
                lock (gate)
                {
                    if (value == '\r') return;
                    if (value == '\n' || line.Length >= 4096) { write(line.ToString()); line.Clear(); }
                    if (value != '\n') line.Append(value);
                }
            }
            public override void Write(string value) { if (value != null) foreach (char c in value) Write(c); }
        }
    }
}
