using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    /// <summary>Metadata only: memory use is bounded by type count and 40 sample rows.</summary>
    internal sealed class ExportReviewSummary
    {
        internal int Count { get; private set; }
        internal long KnownBytes { get; private set; }
        internal int UnknownSizes { get; private set; }
        internal Dictionary<ClassIDType, int> Types { get; } = new();
        internal List<string> Samples { get; } = new();
        // The Animator dialog is itself the review screen and includes its discovered clips.
        internal bool IsAnimatorOnlyConvert(ExportType mode) => mode == ExportType.Convert && Types.Count == 1 && Types.ContainsKey(ClassIDType.Animator);
        internal void Add(string name, ClassIDType type, long size)
        {
            Count++; Types[type] = Types.GetValueOrDefault(type) + 1;
            if (size < 0) UnknownSizes++; else KnownBytes += size;
            if (Samples.Count < 40) Samples.Add($"{type}   {name}");
        }
        internal static ExportReviewSummary Read(FolderAssetCatalog catalog, IEnumerable<int> indices, bool filtered, CancellationToken token)
        {
            var result = new ExportReviewSummary();
            foreach (var index in indices)
            {
                token.ThrowIfCancellationRequested();
                var asset = catalog.Read(index, filtered);
                result.Add(asset.Name, asset.Type, asset.SerializedSize);
            }
            return result;
        }
    }

    internal sealed class ExportReviewDialog : Form
    {
        internal ExportReviewDialog(ExportReviewSummary summary, string directory, ExportType mode, string scope)
        {
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Review export"; StartPosition = FormStartPosition.CenterParent;
            Size = new Size(780, 640); MinimumSize = new Size(620, 480); ShowInTaskbar = false;
            bool animatorStep = mode == ExportType.Convert && summary.Types.ContainsKey(ClassIDType.Animator);
            var title = new Label { Text = animatorStep ? $"선택한 원본 에셋 {summary.Count:N0}개" : $"내보낼 에셋 {summary.Count:N0}개", Dock = DockStyle.Top, Height = 64, Padding = new Padding(16, 14, 12, 6) };
            var settings = Properties.Settings.Default;
            bool models = summary.Types.ContainsKey(ClassIDType.Animator) || summary.Types.ContainsKey(ClassIDType.GameObject);
            string convertInfo = mode != ExportType.Convert ? string.Empty
                : (models || summary.Types.ContainsKey(ClassIDType.Texture2D) || summary.Types.ContainsKey(ClassIDType.Sprite) ? $"이미지 형식: {settings.convertType}\r\n" : "")
                + (animatorStep ? "Animator: 다음 화면에서 함께 내보낼 호환 클립을 직접 체크합니다.\r\n위 에셋 수에는 다음 단계에서 찾는 클립과 종속 텍스처가 포함되지 않습니다.\r\n" : "")
                + (summary.Types.ContainsKey(ClassIDType.AudioClip) ? "오디오: 지원되는 트랙을 변환해 저장합니다.\r\n" : "");
            string bytes = summary.KnownBytes < 1024 * 1024 ? $"{summary.KnownBytes / 1024d:N1} KiB" : $"{summary.KnownBytes / (1024d * 1024):N1} MiB";
            var details = new TextBox { Dock = DockStyle.Top, Height = 225, Multiline = true, ReadOnly = true, TabStop = false,
                ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Text =
                $"대상: {scope}\r\n저장 위치: {Path.GetFullPath(directory)}\r\n방식: {mode}\r\n" +
                $"기존 파일: {(settings.allowDuplicates ? "중복 이름에 번호를 붙여 저장" : "건너뛰기")}\r\n" +
                convertInfo + $"원본 직렬화 크기: {bytes}" + (summary.UnknownSizes > 0 ? $" + 크기 미상 {summary.UnknownSizes:N0}개" : "") +
                (models && mode == ExportType.Convert ? "\r\n연결 텍스처는 같은 이름이 있으면 갱신됩니다." : "") +
                "\r\n최종 파일 수·용량은 트랙, Spine 패키지, 종속 텍스처와 변환 결과에 따라 달라집니다." };
            var types = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(720, 0), Padding = new Padding(4, 8, 4, 12),
                Text = string.Join("   ·   ", summary.Types.OrderBy(p => p.Key.ToString()).Select(p => $"{p.Key} {p.Value:N0}")) };
            var sample = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, TabStop = false, ScrollBars = ScrollBars.Both, WordWrap = false,
                Text = "대상 에셋 예시 (최대 40개)\r\n\r\n" + string.Join("\r\n", summary.Samples) };
            var start = new Button { Text = animatorStep ? "Continue to Animator + clips…" : "Start export", AutoSize = true, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = StudioUi.Row(start, cancel); buttons.Dock = DockStyle.Bottom;
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 12) };
            body.Controls.Add(sample); body.Controls.Add(types); body.Controls.Add(details);
            Controls.Add(body); Controls.Add(buttons); Controls.Add(title);
            StudioUi.Apply(this); title.Font = StudioUi.Title; sample.Font = StudioUi.Monospace; StudioUi.Button(start, primary: true);
            AcceptButton = start; CancelButton = cancel;
            ActiveControl = start;
        }
    }
}
