using System;
using System.Threading;
using System.Windows;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using Serilog;

namespace FModel.ViewModels;

public partial class TabItem
{
    private bool videoTabClosed;
    public StudioVideoPreview VideoPreview { get; private set; }
    public bool HasVideo => VideoPreview != null;

    public void OpenVideo(GameFile entry, AbstractVfsFileProvider provider, CancellationToken token)
    {
        var file = StudioVideoFile.Extract(entry, token);
        var attached = false;
        try
        {
            StudioVideoAudio.Track[] audio = [];
            try { audio = StudioVideoAudio.Discover(provider, entry, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Warning(ex, "Could not find related video audio: {Video}", entry.Path); }
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (videoTabClosed || token.IsCancellationRequested || !ReferenceEquals(Entry, entry)) return;
                CloseVideo();
                VideoPreview = new StudioVideoPreview(file, entry.Name, audio);
                attached = true;
                RaisePropertyChanged(nameof(VideoPreview));
                RaisePropertyChanged(nameof(HasVideo));
            });
        }
        finally { if (!attached) file.Dispose(); }
    }

    public void CloseVideo(bool tabClosed = false)
    {
        videoTabClosed |= tabClosed;
        VideoPreview?.Dispose();
        VideoPreview = null;
        RaisePropertyChanged(nameof(VideoPreview));
        RaisePropertyChanged(nameof(HasVideo));
    }
}
