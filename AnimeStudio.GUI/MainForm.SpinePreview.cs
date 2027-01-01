using System;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private SpinePreviewControl spinePreview;
        private void InitializeSpinePreview()
        {
            spinePreview = new SpinePreviewControl();
            spinePreview.PreviewError += message => { StatusStripUpdate("Spine: " + message); Logger.Error("Spine preview: " + message); };
            previewPanel.Controls.Add(spinePreview);
        }
        private void ShowSpinePreview(SpinePreviewAsset asset)
        {
            ClearAnimationPreview();
            previewPanel.BackgroundImage = null;
            glControl.Visible = textPreviewBox.Visible = fontPreviewBox.Visible = FMODpanel.Visible = assetInfoLabel.Visible = false;
            tabControl2.SelectedIndex = 0;
            spinePreview.SetAsset(asset);
            StatusStripUpdate($"Spine {asset.Version}: {asset.Name}");
        }
        private void ClearSpinePreview() => spinePreview?.ClearAsset();
    }
}
