using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private VideoPreviewControl videoPreview;
        private CancellationTokenSource videoStagingCancellation;
        private AssetItem videoPreviewItem;
        private ulong videoPreviewKey;
        private FolderAssetCatalog videoAudioCatalog;
        private void InitializeVideoPreview()
        {
            videoPreview = new VideoPreviewControl(); previewPanel.Controls.Add(videoPreview);
            videoPreview.PreviewError += message => { ShowWorkspaceNotice("영상 프리뷰 실패",
                "USM은 CRI 키 또는 AES 키가 맞는지 확인하고 Apply key로 다시 여세요. recover-key 후보도 프레임 검증에 실패할 수 있습니다. 키 외에 데이터 손상·미지원 변형도 원인일 수 있습니다.", message); StatusStripUpdate(message); Logger.Error($"Video preview [{videoPreviewItem?.Text}] key={videoPreviewKey:X16}: {message}"); };
            videoPreview.KeyChanged += async key => { if (videoPreviewItem != null) await OpenVideoPreviewAsync(videoPreviewItem, usmKey: key, catalog: videoAudioCatalog); };
        }
        private async Task OpenVideoPreviewAsync(AssetItem item, CancellationToken token = default, ulong? usmKey = null, FolderAssetCatalog catalog = null)
        {
            ClearWorkspaceIssue();
            ClearVideoPreview(); FMODreset(); videoPreviewItem = item;
            videoAudioCatalog = catalog;
            // vgmstream/src/meta/hca_keys.h: PGR newer-assets CRI key.
            string sourceName = item.IsVirtual ? item.ExternalPath : item.Asset is VideoClip video ? video.m_OriginalPath : item.Text;
            ulong key = usmKey ?? (UsmKnownKeys.TryGet(sourceName, Studio.Game.Type.ToString(), out var knownKey) ? knownKey
                : Studio.Game.Type.ToString().StartsWith("PGR", StringComparison.Ordinal) ? 0x00DF4ED46995B1BCUL : 0);
            string aesKey = null;
            if (!usmKey.HasValue && UsmKnownKeys.TryGetAes(sourceName, Studio.Game.Type.ToString(), out var aes, out var audioKey)) { aesKey = aes; key = audioKey; }
            videoPreviewKey = key;
            var cancellation = videoStagingCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var currentToken = cancellation.Token;
            AudioInput input = null;
            try
            {
                input = await Task.Run(() => item.IsVirtual ? AudioInput.FromFile(item.ExternalPath)
                    : item.Asset is VideoClip clip ? AudioInput.FromResource(clip.m_OriginalPath, clip.m_VideoData, currentToken)
                    : item.Asset is MovieTexture movie ? AudioInput.FromBytes("movie.ogv", movie.m_MovieData, currentToken)
                    : item.Asset is TextAsset text ? AudioInput.FromBytes("video" + (VideoFileFormats.DetectExtension(text.m_Script) ?? Path.GetExtension(text.Name)), text.m_Script, currentToken)
                    : throw new NotSupportedException("This asset is not a video source."), currentToken);
                currentToken.ThrowIfCancellationRequested();
                videoPreview.BringToFront();
                var owned = input; input = null;
                await videoPreview.OpenAsync(owned, system, key, currentToken, aesKey, catalog);
                if (!currentToken.IsCancellationRequested && videoPreview.HasVideo) StatusStripUpdate("Playing selected video.");
            }
            catch (OperationCanceledException) when (currentToken.IsCancellationRequested) { if (token.IsCancellationRequested) throw; }
            catch (Exception error) { if (!currentToken.IsCancellationRequested) { ShowWorkspaceError(error, "영상 프리뷰"); StatusStripUpdate(error.Message); } }
            finally
            {
                input?.Dispose();
                if (ReferenceEquals(videoStagingCancellation, cancellation)) videoStagingCancellation = null;
                cancellation.Dispose();
            }
        }
        private void ClearVideoPreview()
        {
            videoStagingCancellation?.Cancel(); videoStagingCancellation = null;
            videoPreviewItem = null; videoAudioCatalog = null; videoPreview?.Clear();
        }
    }
}
