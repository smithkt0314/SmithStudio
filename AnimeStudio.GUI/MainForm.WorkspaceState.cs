using System;
using System.Drawing;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private bool workspaceSavedOnClose;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal string LastExportDirectory { get => saveDirectoryBackup; set => saveDirectoryBackup = value; }

        private void InitializeWorkspaceState()
        {
            Shown += (_, _) =>
            {
                try
                {
                    var state = WorkspaceState.Read(WorkspaceState.StatePath);
                    if (state == null) return;
                    if (!state.Bounds.IsEmpty)
                    {
                        var work = Screen.FromRectangle(state.Bounds).WorkingArea;
                        var size = new Size(Math.Clamp(state.Bounds.Width, MinimumSize.Width, Math.Max(MinimumSize.Width, work.Width)),
                            Math.Clamp(state.Bounds.Height, MinimumSize.Height, Math.Max(MinimumSize.Height, work.Height)));
                        Bounds = new Rectangle(Math.Clamp(state.Bounds.X, work.Left, Math.Max(work.Left, work.Right - size.Width)),
                            Math.Clamp(state.Bounds.Y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)), size.Width, size.Height);
                    }
                    if (state.Maximized) WindowState = FormWindowState.Maximized;
                    saveDirectoryBackup = state.ExportDirectory ?? string.Empty;
                    enableConsole.Checked = state.ShowLog;
                    logSplit.Panel2Collapsed = !state.ShowLog;
                    animationClipPane.Width = Math.Clamp(state.ClipWidth, 180, 600) * DeviceDpi / 96;
                    if (state.ShowLog) logSplit.SplitterDistance = Math.Clamp(logSplit.Height - state.LogHeight * DeviceDpi / 96,
                        logSplit.Panel1MinSize, Math.Max(logSplit.Panel1MinSize, logSplit.Height - logSplit.Panel2MinSize - logSplit.SplitterWidth));
                    void RestoreSplit() => splitContainer1.SplitterDistance = Math.Clamp((int)(splitContainer1.Width *
                        (double.IsFinite(state.SplitRatio) ? Math.Clamp(state.SplitRatio, .2, .8) : .49)), splitContainer1.Panel1MinSize,
                        Math.Max(splitContainer1.Panel1MinSize, splitContainer1.Width - splitContainer1.Panel2MinSize - splitContainer1.SplitterWidth));
                    RestoreSplit();
                }
                catch (Exception error) { ShowWorkspaceError(error, "작업 화면 복원"); }
            };
            // Persist window layout only; opening sources remains an explicit user action.
            FormClosing += (_, _) =>
            {
                if (workspaceSavedOnClose) return;
                try
                {
                    new WorkspaceState
                    {
                        Bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds,
                        Maximized = WindowState == FormWindowState.Maximized,
                        SplitRatio = splitContainer1.Width > 0 ? (double)splitContainer1.SplitterDistance / splitContainer1.Width : .49,
                        ClipWidth = animationClipPane.Width * 96 / DeviceDpi,
                        ShowLog = !logSplit.Panel2Collapsed,
                        LogHeight = logSplit.Panel2.Height * 96 / DeviceDpi,
                        ExportDirectory = saveDirectoryBackup
                    }.Save(WorkspaceState.StatePath);
                    workspaceSavedOnClose = true;
                }
                catch (Exception error) { Logger.Warning("작업 화면 저장: " + error.Message); }
            };
        }
    }
}
