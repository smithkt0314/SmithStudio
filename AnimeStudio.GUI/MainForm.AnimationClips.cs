using System;
using System.Linq;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private readonly Panel animationClipPane = new() { Name = "animationClipPane", Dock = DockStyle.Right, Width = 310, Visible = false };
        private readonly Splitter animationClipSplitter = new() { Dock = DockStyle.Right, Width = 5, MinSize = 180, MinExtra = 120, Visible = false };
        private readonly ListView animationClipList = new() { Name = "animationClipList", Dock = DockStyle.Fill,
            View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
        private readonly TextBox animationClipSearch = new() { Dock = DockStyle.Fill, PlaceholderText = "Search compatible clips…" };
        private readonly Label animationClipCount = new() { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(10, 6, 4, 0) };
        private readonly System.Windows.Forms.Timer animationClipTimer = new() { Interval = 150 };
        private CatalogAsset[] compatibleAnimationClips = Array.Empty<CatalogAsset>();
        private bool updatingAnimationClips;

        private void InitializeAnimationClipList()
        {
            animationClipList.Columns.Add("AnimationClip", 285);
            var heading = new Label { Text = "ANIMATION CLIPS", Dock = DockStyle.Top, Height = 32, Padding = new Padding(10, 8, 4, 0) };
            var query = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(10, 4, 10, 6) };
            query.Controls.Add(animationClipSearch);
            var find = StudioUi.Row(animationFindClips);
            animationClipPane.Controls.Add(animationClipList);
            animationClipPane.Controls.Add(animationClipCount);
            animationClipPane.Controls.Add(find);
            animationClipPane.Controls.Add(query);
            animationClipPane.Controls.Add(heading);
            // The workspace applies the shared theme after initialization.
            heading.HandleCreated += (_, _) => { heading.Font = StudioUi.Strong; heading.ForeColor = StudioUi.Text; };
            animationClipSplitter.HandleCreated += (_, _) => animationClipSplitter.BackColor = StudioUi.Border;
            previewPanel.Controls.Add(animationClipSplitter);
            previewPanel.Controls.Add(animationClipPane);
            // Bottom playback docks first, then the clip pane and its divider,
            // leaving DockStyle.Fill controls only the remaining viewport.
            animationClipSplitter.SendToBack();
            animationClipPane.SendToBack();
            animationClipSearch.TextChanged += (_, _) => RefreshAnimationClipList();
            animationClipList.SizeChanged += (_, _) => animationClipList.Columns[0].Width = Math.Max(100,
                animationClipList.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
            void QueueClip()
            {
                if (updatingAnimationClips) return;
                animationClipTimer.Stop();
                if (animationClipList.SelectedItems.Count > 0) animationClipTimer.Start();
            }
            animationClipList.SelectedIndexChanged += (_, _) => QueueClip();
            animationClipList.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && animationClipList.GetItemAt(e.X, e.Y) != null) QueueClip();
            };
            animationClipTimer.Tick += async (_, _) =>
            {
                animationClipTimer.Stop();
                if (animationClipList.SelectedItems.Count > 0 && animationBrowser != null)
                    await animationBrowser.PlayCompatibleClip((CatalogAsset)animationClipList.SelectedItems[0].Tag);
            };
        }

        private void ClearAnimationClipList()
        {
            animationClipTimer.Stop();
            compatibleAnimationClips = Array.Empty<CatalogAsset>();
            updatingAnimationClips = true;
            try { animationClipSearch.Clear(); animationClipList.Items.Clear(); }
            finally { updatingAnimationClips = false; }
            animationClipCount.Text = "";
            animationClipPane.Visible = animationClipSplitter.Visible = false;
        }

        private void RefreshAnimationClipList()
        {
            if (updatingAnimationClips) return;
            animationClipTimer.Stop();
            var selected = animationClipList.SelectedItems.Count > 0 ? (CatalogAsset)animationClipList.SelectedItems[0].Tag : null;
            var query = animationClipSearch.Text.Trim();
            updatingAnimationClips = true;
            animationClipList.BeginUpdate();
            try
            {
                animationClipList.Items.Clear();
                foreach (var clip in compatibleAnimationClips)
                {
                    if (!clip.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    var prefix = animationModelName + "_";
                    var title = !string.IsNullOrEmpty(animationModelName) && clip.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        ? clip.Name[prefix.Length..] : clip.Name;
                    var row = new ListViewItem(title) { Tag = clip, ToolTipText = clip.Name + "\r\n" + clip.Container };
                    animationClipList.Items.Add(row);
                    if (selected != null && clip.PathID == selected.PathID && clip.SerializedFileName == selected.SerializedFileName)
                        row.Selected = true;
                }
                animationClipCount.Text = query.Length == 0 ? $"{compatibleAnimationClips.Length:N0} clips · Click to play"
                    : $"{animationClipList.Items.Count:N0} / {compatibleAnimationClips.Length:N0} clips";
            }
            finally { animationClipList.EndUpdate(); updatingAnimationClips = false; }
        }
    }
}
