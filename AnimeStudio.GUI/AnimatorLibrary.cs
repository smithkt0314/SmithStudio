using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed record RegisteredAnimator(string Folder, GameType Game, CatalogAsset Asset, CatalogInput Input = null);

    internal sealed class AnimatorLibrary : Form
    {
        private readonly MainForm parent;
        private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false };
        private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(6) };
        private readonly Button add = new() { Text = "Register selected Animator(s)", AutoSize = true };
        private readonly Button remove = new() { Text = "Remove", AutoSize = true };
        private readonly Button export = new() { Text = "Export Animator + clips…", AutoSize = true };
        private readonly Button preview = new() { Text = "Preview selected", AutoSize = true };
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
        private bool working, refreshing, closeRequested;

        public AnimatorLibrary(MainForm parent)
        {
            this.parent = parent; Text = "Animator Library";
            StartPosition = FormStartPosition.CenterParent; Size = new Size(820, 450); MinimumSize = new Size(560, 300);
            list.Columns.Add("Animator", 225); list.Columns.Add("Container", 350); list.Columns.Add("Folder", 420);
            var bar = StudioUi.Row(add, preview, remove, export);
            Controls.Add(list); Controls.Add(status); Controls.Add(bar);
            StudioUi.Apply(this);
            StudioUi.Button(export, primary: true);
            BackColor = status.BackColor = StudioUi.Background;
            bar.Padding = new Padding(12, 10, 8, 10);
            status.Padding = new Padding(12, 8, 12, 8); status.Height = 62;
            var heading = new Label { Text = "ANIMATOR LIBRARY", Dock = DockStyle.Top, Height = 42,
                Padding = new Padding(12, 14, 12, 0), Font = StudioUi.Strong, ForeColor = StudioUi.Text, BackColor = StudioUi.Surface };
            Controls.Add(heading);
            Size = new Size(1000, 560); MinimumSize = new Size(700, 350);
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            list.SelectedIndexChanged += (_, _) => QueuePreview();
            // SelectedIndexChanged does not fire when clicking an already selected row.
            list.MouseClick += (_, e) => { if(e.Button==MouseButtons.Left && list.GetItemAt(e.X,e.Y)!=null)QueuePreview(); };
            list.ItemActivate += async (_, _) => await PreviewFocused(); // double click / Enter
            timer.Tick += async (_, _) => await PreviewFocused();
            preview.Click += async (_, _) => await PreviewFocused();
            add.Click += async (_, _) => await Run(parent.RegisterSelectedAnimators,
                () => $"등록 {parent.RegisteredAnimators.Count:N0}개 · 목록에서 Animator를 선택하면 프리뷰를 불러옵니다.");
            remove.Click += (_, _) => { timer.Stop(); parent.RemoveRegisteredAnimators(list.SelectedItems.Cast<ListViewItem>().Select(i => (RegisteredAnimator)i.Tag).ToArray()); };
            export.Click += async (_, _) =>
            {
                timer.Stop(); var entries = list.SelectedItems.Cast<ListViewItem>().Select(i => (RegisteredAnimator)i.Tag).ToArray();
                if (entries.Length > 0) await Run(() => parent.ExportRegisteredAnimators(entries));
            };
            FormClosing += (_, e) => { timer.Stop(); if (working) { e.Cancel = true; closeRequested = true; status.Text = "현재 작업 완료 후 창을 닫습니다."; } };
            FormClosed += (_, _) => timer.Dispose();
            RefreshEntries();
        }

        private RegisteredAnimator FocusedAnimator() => list.FocusedItem?.Selected == true ? (RegisteredAnimator)list.FocusedItem.Tag
            : list.SelectedItems.Count > 0 ? (RegisteredAnimator)list.SelectedItems[list.SelectedItems.Count - 1].Tag : null;

        private void QueuePreview()
        {
            if (refreshing || working || closeRequested) return;
            timer.Stop(); timer.Start();
        }

        private async Task PreviewFocused()
        {
            timer.Stop();
            var item=FocusedAnimator();
            if(item!=null)await Run(()=>parent.PreviewRegisteredAnimator(item));
        }

        public void RefreshEntries()
        {
            if (IsDisposed) return;
            refreshing = true; list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in parent.RegisteredAnimators)
                    list.Items.Add(new ListViewItem(new[] { entry.Asset.Name, entry.Asset.Container, entry.Folder }) { Tag = entry });
                status.Text = $"등록 {list.Items.Count:N0}개 · 한 번 클릭하면 메인 창에 프리뷰를 불러옵니다.\r\n에셋 참조만 저장합니다. 다음 실행에도 목록이 유지됩니다.";
            }
            finally { refreshing = false; list.EndUpdate(); }
        }

        private async Task Run(Func<Task> action, Func<string> completedText = null)
        {
            if (working) return;
            working = true; list.Enabled = add.Enabled = preview.Enabled = remove.Enabled = export.Enabled = false;
            status.Text = "프리뷰 작업을 기다리는 중... 폴더가 닫혀 있으면 원본 폴더의 목록을 다시 엽니다.";
            try { await action(); status.Text = completedText?.Invoke() ?? "완료. 다른 Animator를 클릭하면 프리뷰가 전환됩니다."; }
            catch (Exception e) { status.Text = e.Message; Logger.Error(e.ToString()); }
            finally
            {
                working = false;
                list.Enabled = add.Enabled = preview.Enabled = remove.Enabled = export.Enabled = true;
                if (closeRequested) Close();
            }
        }
    }
}
