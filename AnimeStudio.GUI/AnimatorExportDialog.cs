using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;

namespace AnimeStudio.GUI
{
    internal sealed class AnimatorExportDialog : Form
    {
        private readonly FolderAssetCatalog catalog;
        private readonly CatalogAsset animator;
        private readonly string directory;
        private readonly CancellationTokenSource cancel;
        private readonly ListView clips = new() { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, ShowItemToolTips = true };
        private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(8) };
        private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 14 };
        private readonly Button export = new() { Text = "Export Animator + checked clips", AutoSize = true, Enabled = false };
        private readonly Button all = new() { Text = "Check all", AutoSize = true, Enabled = false };
        private readonly Button none = new() { Text = "Uncheck all", AutoSize = true, Enabled = false };
        private readonly Button close = new() { Text = "Cancel", AutoSize = true };
        private readonly CheckBox overwrite = new() { Text = "Overwrite existing files", AutoSize = true };
        private readonly CheckBox textures = new() { Text = "Include textures", AutoSize = true, Checked = true };
        private readonly TextBox review = new() { Dock = DockStyle.Top, Height = 110, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
        private readonly Label fileCount = new() { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 6, 8, 0) };
        private CatalogAnimatorExporter exporter;
        private bool working, closeRequested, updatingClips;
        public string Summary { get; private set; } = "Animator export canceled.";

        public AnimatorExportDialog(FolderAssetCatalog catalog, CatalogAsset animator, string directory, CancellationToken token)
        {
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            this.catalog = catalog; this.animator = animator; this.directory = directory;
            cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            Text = "Export Animator — " + animator.Name;
            StartPosition = FormStartPosition.CenterParent; Size = new Size(900, 560); MinimumSize = new Size(650, 400);
            clips.Columns.Add("AnimationClip", 420); clips.Columns.Add("Container", 280); clips.Columns.Add("PathID", 160);
            var info = new Label { Dock = DockStyle.Top, Height = 90, Padding = new Padding(8), Text =
                $"Animator: {animator.Name}\r\n아래 호환 클립 중 함께 내보낼 항목을 체크하세요. Check all로 전체 선택할 수 있습니다.\r\nAnimator FBX와 체크한 클립별 FBX(모델·스켈레톤·모프 포함)를 각각 저장합니다." };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
            buttons.Controls.AddRange(new Control[] { all, none, textures, overwrite, export, close });
            Controls.Add(clips); Controls.Add(progress); Controls.Add(status); Controls.Add(buttons); Controls.Add(fileCount); Controls.Add(review); Controls.Add(info);
            StudioUi.Apply(this);
            StudioUi.Button(export, primary: true);
            fileCount.Font = StudioUi.Strong;
            clips.ItemChecked += (_, _) => UpdateReview();
            textures.CheckedChanged += (_, _) => UpdateReview();
            overwrite.CheckedChanged += (_, _) => UpdateReview();
            all.Click += (_, _) => SetClipsChecked(true);
            none.Click += (_, _) => SetClipsChecked(false);
            export.Click += async (_, _) => await Export();
            close.Click += (_, _) => Close();
            Shown += async (_, _) => await Scan();
            FormClosing += (_, e) => { if (working) { closeRequested = true; cancel.Cancel(); e.Cancel = true; status.Text = "현재 작업을 마치는 중..."; } };
            FormClosed += (_, _) => { exporter?.Dispose(); cancel.Dispose(); };
        }

        private static ModelConverter.Options ConversionOptions(Game game) => new()
        {
            game = game, imageFormat = Properties.Settings.Default.convertType,
            exportMaterials = Properties.Settings.Default.exportMaterials, materials = new HashSet<Material>(),
            uvs = JsonConvert.DeserializeObject<Dictionary<string, (bool, int)>>(Properties.Settings.Default.uvs),
            texs = JsonConvert.DeserializeObject<Dictionary<string, int>>(Properties.Settings.Default.texs)
        };

        private async Task Scan()
        {
            working = true; status.Text = "Animator를 읽고 호환 클립을 찾는 중...";
            var options = ConversionOptions(catalog.Game);
            var reports = new Progress<AnimationSearchProgress>(p =>
            {
                if (IsDisposed || closeRequested) return;
                progress.Value = p.Total == 0 ? 0 : (int)(p.Completed * 100L / p.Total);
                status.Text = $"클립 검사 {p.Completed:N0}/{p.Total:N0} · 호환 {p.Matches:N0} · 캐시 {p.Cached:N0} · 읽기 실패 {p.Failed:N0}";
            });
            try
            {
                var result = await Task.Run(() =>
                {
                    exporter = new(catalog, animator, options, cancel.Token);
                    return exporter.FindClips(cancel.Token, reports);
                }, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                PopulateClips(result.Assets);
                all.Enabled = none.Enabled = result.Matches > 0; export.Enabled = true;
                status.Text = $"호환 클립 {result.Matches:N0}개. 함께 내보낼 클립을 체크하세요. 선택하지 않으면 Animator만 저장합니다.\r\n{directory}";
                if (result.Failed > 0) status.Text += $" (읽기 실패 {result.Failed}개)";
                progress.Value = 100;
                UpdateReview();
            }
            catch (OperationCanceledException) { Summary = "Animator export canceled."; }
            catch (Exception e) { status.Text = "클립 검사 실패: " + e.Message + "\r\n" + WorkspaceErrorGuide.For(e); Logger.Error(e.ToString()); }
            finally { working = false; UpdateReview(); if (closeRequested || cancel.IsCancellationRequested) Close(); }
        }

        private void PopulateClips(IReadOnlyList<CatalogAsset> entries)
        {
            updatingClips = true;
            clips.BeginUpdate();
            try
            {
                clips.Items.Clear();
                foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.PathID))
                    clips.Items.Add(new ListViewItem(new[] { entry.Name, entry.Container, entry.PathID.ToString() }) { Tag = entry, ToolTipText = entry.Name + "\r\n" + entry.Container });
            }
            finally { clips.EndUpdate(); updatingClips = false; }
            UpdateReview();
        }

        private void SetClipsChecked(bool value)
        {
            updatingClips = true;
            clips.BeginUpdate();
            try { foreach (ListViewItem item in clips.Items) item.Checked = value; }
            finally { clips.EndUpdate(); updatingClips = false; }
            UpdateReview();
        }

        private CatalogAsset[] SelectedClips() => clips.CheckedItems.Cast<ListViewItem>().Select(i => (CatalogAsset)i.Tag).ToArray();

        private async Task Export()
        {
            var entries = SelectedClips();
            var options = Exporter.GetFbxOptions(); var replace = overwrite.Checked; var includeTextures = textures.Checked;
            working = true; clips.Enabled = all.Enabled = none.Enabled = export.Enabled = overwrite.Enabled = textures.Enabled = false;
            var reports = new Progress<AnimatorExportProgress>(p =>
            {
                if (IsDisposed || closeRequested) return;
                progress.Value = (int)(p.Completed * 100L / p.Total);
                status.Text = $"내보내기 {p.Completed:N0}/{p.Total:N0}: {p.Name}";
            });
            try
            {
                var result = await Task.Run(() => exporter.Export(directory, entries, options, replace, cancel.Token, reports, includeTextures), cancel.Token);
                Summary = $"저장 {result.Written}개, 기존 파일 건너뜀 {result.Skipped}개, 실패 {result.Errors.Count}개.";
                status.Text = Summary + "\r\n" + (result.Errors.FirstOrDefault() ?? directory);
                if (result.Errors.Count == 0) { DialogResult = DialogResult.OK; closeRequested = true; }
                else { close.Text = "Close"; }
            }
            catch (OperationCanceledException) { Summary = "내보내기가 중단됐습니다. 완료된 파일은 유지됩니다."; }
            catch (Exception e) { status.Text = Summary = "내보내기 실패: " + e.Message + "\r\n" + WorkspaceErrorGuide.For(e); Logger.Error(e.ToString()); }
            finally
            {
                working = false;
                if (closeRequested || cancel.IsCancellationRequested) Close();
                else clips.Enabled = all.Enabled = none.Enabled = export.Enabled = overwrite.Enabled = textures.Enabled = true;
            }
        }

        private void UpdateReview()
        {
            if (updatingClips) return;
            var count = clips.CheckedItems.Count;
            fileCount.Text = $"Animator FBX 1개 + 클립 FBX {count:N0}개 = FBX 총 {count + 1:N0}개";
            export.Text = $"Export {count + 1:N0} FBX files";
            if (exporter == null || working) return;
            review.Text = $"저장 위치: {exporter.OutputDirectory(directory)}\r\n" +
                $"머티리얼: {exporter.MaterialCount:N0}개 · 텍스처: {(textures.Checked ? exporter.TextureCount.ToString("N0") + "개 (FBX 저장 폴더별 출력)" : "제외")}\r\n" +
                $"기존 FBX: {(overwrite.Checked ? "덮어쓰기" : "건너뛰기")} · 연결 텍스처는 같은 이름이 있으면 갱신됩니다.\r\n" +
                "체크한 클립은 Animations 폴더에 각각 저장합니다. 위 개수는 텍스처를 제외한 FBX 수입니다.";
        }
    }
}
