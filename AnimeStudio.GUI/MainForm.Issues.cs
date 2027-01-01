using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal static class WorkspaceErrorGuide
    {
        internal static string For(Exception error) => error switch
        {
            FileNotFoundException or DirectoryNotFoundException => "원본 또는 종속 파일을 찾지 못했습니다. 원본 폴더 경로를 확인하고, 게임 업데이트 후에는 최신 Map을 다시 빌드하세요.",
            UnauthorizedAccessException => "파일에 접근할 수 없습니다. 원본·내보내기 폴더의 접근 권한을 확인하거나 다른 저장 폴더를 선택하세요.",
            DllNotFoundException or BadImageFormatException or EntryPointNotFoundException => "디코더 라이브러리를 불러오지 못했습니다. 같은 빌드에 포함된 DLL과 실행 파일을 한 폴더에 두고 x64 버전으로 실행하세요.",
            OutOfMemoryException => "메모리가 부족합니다. 현재 프리뷰를 해제하고 선택한 항목만 다시 여세요. 대형 폴더는 디스크 카탈로그에서 필요한 에셋만 불러오세요.",
            EndOfStreamException or InvalidDataException => "데이터를 정상적으로 해석하지 못했습니다. 게임 프로필·Unity 버전과 Map이 현재 게임 파일에 맞는지 확인하세요. 파일 손상 또는 미지원 형식일 가능성도 있습니다.",
            NotSupportedException => "현재 프리뷰가 지원하지 않는 형식일 수 있습니다. Raw 내보내기를 사용하거나 해당 형식의 디코더 설정을 확인하세요.",
            IOException => "파일을 읽거나 쓰지 못했습니다. 디스크 여유 공간, 경로와 파일 사용 중 여부를 확인하세요.",
            _ => "아래 오류 내용을 확인한 뒤 다시 시도하세요. 반복되면 Details에서 로그를 확인할 수 있습니다."
        };
    }

    partial class MainForm
    {
        private Panel issuePanel;
        private Label issueTitle, issueMessage;
        private string issueDetails;
        private void InitializeWorkspaceIssues()
        {
            issueTitle = new Label { Dock = DockStyle.Top, Height = 24, AutoEllipsis = true };
            issueMessage = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
            var text = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 4, 6) };
            text.Controls.Add(issueMessage); text.Controls.Add(issueTitle);
            var details = new Button { Text = "Details", AutoSize = true };
            var dismiss = new Button { Text = "Dismiss", AutoSize = true };
            var actions = StudioUi.Row(details, dismiss); actions.Dock = DockStyle.Right;
            actions.Width = actions.PreferredSize.Width;
            issuePanel = new Panel { Name = "workspaceIssue", Dock = DockStyle.Top, Height = 96, Visible = false };
            issuePanel.Controls.Add(text); issuePanel.Controls.Add(actions);
            StudioUi.Apply(issuePanel); issueTitle.Font = StudioUi.Strong;
            issueTitle.ForeColor = System.Drawing.Color.FromArgb(235, 180, 114);
            Controls.Add(issuePanel);
            // Reverse docking order: menu, workspace header, issue, workspace.
            Controls.SetChildIndex(issuePanel, Controls.Count - 1);
            var header = Controls["workspaceHeader"];
            if (header != null) Controls.SetChildIndex(header, Controls.Count - 1);
            Controls.SetChildIndex(menuStrip1, Controls.Count - 1);
            dismiss.Click += (_, _) => issuePanel.Visible = false;
            details.Click += (_, _) =>
            {
                using var dialog = new Form { AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi, Text = "Operation details", StartPosition = FormStartPosition.CenterParent,
                    Size = new Size(850, 480), MinimizeBox = false, ShowInTaskbar = false };
                var content = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Both, WordWrap = false, Text = issueDetails ?? issueMessage.Text };
                var showLog = new Button { Text = "Show log panel", AutoSize = true };
                var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                dialog.Controls.Add(content); var row = StudioUi.Row(showLog, close); row.Dock = DockStyle.Bottom; dialog.Controls.Add(row);
                StudioUi.Apply(dialog); content.Font = StudioUi.Monospace; dialog.CancelButton = close;
                showLog.Click += (_, _) => { enableConsole.Checked = true; logSplit.Panel2Collapsed = false; FlushDockedLog(); dialog.Close(); };
                dialog.ShowDialog(this);
            };
        }

        internal void ClearWorkspaceIssue() { if (issuePanel != null) issuePanel.Visible = false; }
        internal void ShowWorkspaceNotice(string title, string guidance, string details = null)
        {
            if (IsDisposed || issuePanel == null) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => ShowWorkspaceNotice(title, guidance, details))); return; }
            issueTitle.Text = title; issueMessage.Text = guidance;
            issueDetails = title + Environment.NewLine + guidance + Environment.NewLine + Environment.NewLine + (details ?? string.Empty);
            issuePanel.Height = Math.Max(96 * DeviceDpi / 96, TextRenderer.MeasureText(guidance, StudioUi.Body,
                new Size(Math.Max(200, ClientSize.Width - 280), 0), TextFormatFlags.WordBreak).Height + 52 * DeviceDpi / 96);
            issuePanel.Visible = true;
        }
        internal void ShowWorkspaceError(Exception error, string operation)
        {
            if (error is OperationCanceledException) return;
            ShowWorkspaceNotice(operation + " 실패", WorkspaceErrorGuide.For(error), error.ToString());
            Logger.Error(operation + ": " + error);
        }
    }
}
