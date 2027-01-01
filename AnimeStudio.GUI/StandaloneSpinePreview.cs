using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI;

internal sealed class StandaloneSpinePreview : Form
{
    private readonly SpinePreviewControl preview = new();
    private readonly ComboBox version = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly Label message = new() { Dock = DockStyle.Bottom, AutoSize = false, Height = 45, Padding = new Padding(10) };
    private readonly string source;
    private CancellationTokenSource pending;
    public StandaloneSpinePreview(string file)
    {
        StudioUi.Dark = true;
        source = Path.GetFullPath(file); Text = "SmithStudio · Spine · " + Path.GetFileName(file); Width = 1080; Height = 780; MinimumSize = new Size(700, 500);
        Controls.Add(preview); Controls.Add(message);
        var row = StudioUi.Row(StudioUi.Label("Spine 입력"), version); row.Dock = DockStyle.Top; Controls.Add(row);
        version.Items.AddRange(SmithStudio.SpineInputSettings.Versions); version.SelectedItem = SpinePreviewLoader.Input.Version;
        version.SelectedIndexChanged += async (_, _) =>
        {
            try { SpinePreviewLoader.Input.Select((string)version.SelectedItem); await Reload(); }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        preview.PreviewError += text => message.Text = text;
        Shown += async (_, _) => await Reload();
        FormClosed += (_, _) => { pending?.Cancel(); preview.ClearAsset(); };
        StudioUi.Apply(this); preview.ApplyWorkspaceStyle();
    }
    private async Task Reload()
    {
        pending?.Cancel(); using var cancel = new CancellationTokenSource(); pending = cancel;
        preview.ClearAsset(); message.Text = "Spine 입력을 읽는 중…";
        try
        {
            var asset = await Task.Run(() => SpinePreviewLoader.LoadFile(source, cancel.Token), cancel.Token);
            if (IsDisposed || cancel.IsCancellationRequested) { asset.Dispose(); return; }
            preview.SetAsset(asset); message.Text = $"감지: Spine {asset.Version} · 입력 선택: {SpinePreviewLoader.Input.Version}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!IsDisposed && !cancel.IsCancellationRequested) message.Text = "Spine 프리뷰 실패: " + ex.Message; }
        finally { if (ReferenceEquals(pending, cancel)) pending = null; }
    }
}
