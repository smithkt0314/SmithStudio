using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Markup;
using Serilog;
using Microsoft.Win32;

namespace FModel;

public sealed class StudioVideoPreview : UserControl, IDisposable
{
    private static readonly HashSet<StudioVideoPreview> Players = new();
    private readonly StudioVideoFile file;
    private readonly MediaElement media;
    private readonly Slider seek;
    private readonly TextBlock status, time;
    private readonly CheckBox loop;
    private readonly DispatcherTimer timer;
    private readonly StudioVideoAudio audio;
    private readonly Button export, cancelExport;
    private readonly string videoName;
    private CancellationTokenSource exportCancellation;
    private bool disposed, opened, firstOpen = true, playing, dragging, updating;
    private TimeSpan resume;

    internal StudioVideoPreview(StudioVideoFile file, string name, StudioVideoAudio.Track[] audioTracks = null)
    {
        this.file = file;
        videoName = name;
        Players.Add(this);
        Background = new SolidColorBrush(Color.FromRgb(37, 37, 48));
        Foreground = new SolidColorBrush(Color.FromRgb(225, 225, 230));
        Focusable = true;
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bar = new WrapPanel { Margin = new Thickness(10, 8, 10, 8) };
        AddButton(bar, "Play", Play);
        AddButton(bar, "Pause", Pause);
        AddButton(bar, "Stop", Stop);
        loop = new CheckBox { Content = "Loop", Foreground = Foreground, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 16, 0) };
        bar.Children.Add(loop);
        bar.Children.Add(new TextBlock { Text = "Volume", VerticalAlignment = VerticalAlignment.Center });
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = .8, Width = 100, Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Volume" };
        bar.Children.Add(volume);
        export = new Button { Content = "Export MP4 with audio…", IsEnabled = false, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 6, 0),
            ToolTip = "Save the full video with checked audio tracks and offsets. Preview volume is for monitoring only." };
        export.Click += async (_, _) => await ExportWithAudioAsync();
        bar.Children.Add(export);
        cancelExport = new Button { Content = "Cancel export", Padding = new Thickness(12, 4, 12, 4), Visibility = Visibility.Collapsed };
        cancelExport.Click += (_, _) => { exportCancellation?.Cancel(); cancelExport.IsEnabled = false; };
        bar.Children.Add(cancelExport);
        time = new TextBlock { Text = "00:00 / 00:00", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        layout.Children.Add(bar);
        media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            Stretch = Stretch.Uniform, Volume = volume.Value, ScrubbingEnabled = true };
        var canvas = new Border { Background = Brushes.Black, Child = media };
        Grid.SetRow(canvas, 1); layout.Children.Add(canvas);
        seek = new Slider { Minimum = 0, Maximum = 1, IsEnabled = false, IsMoveToPointEnabled = true,
            Height = 28, MinHeight = 28, SmallChange = 5, LargeChange = 15, ToolTip = "Click or drag to seek; arrow keys: 5 seconds",
            Template = (ControlTemplate)XamlReader.Parse("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
                  <Grid Background="Transparent" MinHeight="28">
                    <Border Height="6" Background="#50556A" CornerRadius="3" Margin="6,0"/>
                    <Track x:Name="PART_Track" Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                           Value="{TemplateBinding Value}" IsDirectionReversed="False">
                      <Track.DecreaseRepeatButton>
                        <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                          <RepeatButton.Template><ControlTemplate TargetType="RepeatButton">
                            <Border Height="6" Background="#7FAAFF" CornerRadius="3"/>
                          </ControlTemplate></RepeatButton.Template>
                        </RepeatButton>
                      </Track.DecreaseRepeatButton>
                      <Track.Thumb><Thumb Width="14" Height="22" Cursor="Hand">
                        <Thumb.Template><ControlTemplate TargetType="Thumb">
                          <Border Background="#BCD3FF" BorderBrush="#749EE8" BorderThickness="1" CornerRadius="5"/>
                        </ControlTemplate></Thumb.Template>
                      </Thumb></Track.Thumb>
                      <Track.IncreaseRepeatButton>
                        <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                          <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                        </RepeatButton>
                      </Track.IncreaseRepeatButton>
                    </Track>
                  </Grid>
                  <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers>
                </ControlTemplate>
                """) };
        var timeline = new Grid();
        timeline.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeline.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timeline.Children.Add(time);
        timeline.Children.Add(new TextBlock { Text = "Click / drag to seek · ← → 5s", HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(170, 180, 202)) });
        Grid.SetRow(seek, 1); timeline.Children.Add(seek);
        var timelinePanel = new Border { Background = new SolidColorBrush(Color.FromRgb(29, 29, 39)), Padding = new Thickness(12, 7, 12, 4), Child = timeline };
        Grid.SetRow(timelinePanel, 2); layout.Children.Add(timelinePanel);
        status = new TextBlock { Text = "Opening " + name, Margin = new Thickness(12, 4, 12, 10), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(status, 4); layout.Children.Add(status);
        audio = new StudioVideoAudio(audioTracks ?? [], () => (media.Position, playing, media.Volume));
        Grid.SetRow(audio.View, 3); layout.Children.Add(audio.View);
        Content = layout;
        volume.ValueChanged += (_, _) => { media.Volume = volume.Value; audio.Sync(); };
        seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
        seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { dragging = false; Seek(); }));
        seek.ValueChanged += (_, _) => { if (!updating && !dragging) Seek(); };
        media.MediaOpened += (_, _) =>
        {
            if (disposed || !IsLoaded) return;
            opened = true;
            export.IsEnabled = exportCancellation == null;
            seek.IsEnabled = media.NaturalDuration.HasTimeSpan && media.NaturalDuration.TimeSpan.TotalSeconds > 0;
            seek.Maximum = seek.IsEnabled ? media.NaturalDuration.TimeSpan.TotalSeconds : 1;
            media.Position = resume;
            status.Text = $"{name} · {media.NaturalVideoWidth} × {media.NaturalVideoHeight}" +
                (media.HasAudio ? " · Embedded audio" : audioTracks?.Length > 0 ? " · Related Wwise audio" : " · No embedded/related audio found");
            audio.Activate(!media.HasAudio);
            if (firstOpen) { firstOpen = false; Play(); }
            else { media.Pause(); playing = false; UpdateTime(); }
        };
        media.MediaEnded += (_, _) =>
        {
            if (loop.IsChecked == true) { media.Position = TimeSpan.Zero; audio.Sync(true); Play(); }
            else Pause();
        };
        media.MediaFailed += (_, args) =>
        {
            playing = false; opened = false; timer.Stop(); seek.IsEnabled = false;
            export.IsEnabled = false;
            audio.Suspend();
            status.Text = "영상 재생 실패: " + args.ErrorException.Message;
            Log.Error(args.ErrorException, "Video preview failed: {FileName}", name);
        };
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => UpdateTime();
        Loaded += (_, _) =>
        {
            if (disposed) return;
            media.Source = new Uri(file.FilePath, UriKind.Absolute);
            // Opening in Manual mode requires a playback command to request metadata.
            media.Play();
        };
        Unloaded += (_, _) => Suspend();
        canvas.MouseLeftButtonDown += (_, _) => Focus();
        KeyDown += (_, args) =>
        {
            if (args.OriginalSource is TextBoxBase) return;
            if (args.Key is Key.Left or Key.Right && args.OriginalSource is not Slider && seek.IsEnabled)
            {
                seek.Value = Math.Clamp(media.Position.TotalSeconds + (args.Key == Key.Left ? -5 : 5), 0, seek.Maximum);
                args.Handled = true; return;
            }
            if (args.Key != Key.Space || args.OriginalSource is ButtonBase or Slider) return;
            if (playing) Pause(); else Play();
            args.Handled = true;
        };
    }

    private static void AddButton(Panel bar, string title, Action action)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0) };
        button.Click += (_, _) => action();
        bar.Children.Add(button);
    }

    private void Play()
    {
        if (disposed || !opened) return;
        if (media.NaturalDuration.HasTimeSpan && media.Position >= media.NaturalDuration.TimeSpan) media.Position = TimeSpan.Zero;
        media.Play(); playing = true; audio.Sync(true); timer.Start();
    }

    public void Pause()
    {
        if (disposed || !opened) return;
        media.Pause(); playing = false; timer.Stop(); UpdateTime();
    }

    private void Stop()
    {
        if (disposed || !opened) return;
        media.Stop(); resume = TimeSpan.Zero; playing = false; timer.Stop(); audio.Sync(true); UpdateTime();
    }

    private void Seek()
    {
        if (disposed || !opened || !seek.IsEnabled) return;
        media.Position = TimeSpan.FromSeconds(seek.Value);
        audio.Sync(true);
        UpdateTime();
    }

    private void UpdateTime()
    {
        if (disposed || !opened) return;
        updating = true;
        if (!dragging) seek.Value = Math.Clamp(media.Position.TotalSeconds, 0, seek.Maximum);
        updating = false;
        var duration = media.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        time.Text = $"{Format(media.Position)} / {Format(duration)}";
        audio.Sync();
    }

    private static string Format(TimeSpan value) => value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"mm\:ss");

    public async Task ExportWithAudioAsync()
    {
        if (disposed || !opened || exportCancellation != null) return;
        if (!media.HasAudio && audio.CaptureExportTracks().Length == 0)
        { status.Text = "내보낼 대사·음악·효과음을 하나 이상 선택하세요."; return; }
        var dialog = new SaveFileDialog { Title = "Export MP4 with audio", Filter = "MP4 video (*.mp4)|*.mp4", DefaultExt = ".mp4",
            AddExtension = true, OverwritePrompt = true, FileName = Path.GetFileNameWithoutExtension(videoName) + "_with_audio.mp4" };
        var owner = Window.GetWindow(this);
        if ((owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true || disposed || !opened) return;
        exportCancellation = new CancellationTokenSource();
        export.IsEnabled = false; cancelExport.Visibility = Visibility.Visible; cancelExport.IsEnabled = true;
        var progress = new Progress<string>(message => { if (!disposed) status.Text = message; });
        try
        {
            await ExportToAsync(dialog.FileName, true, exportCancellation.Token, progress);
            if (!disposed) status.Text = "Exported MP4 with audio: " + dialog.FileName;
            Log.Information("Exported MP4 with audio: {File}", dialog.FileName);
        }
        catch (OperationCanceledException) { if (!disposed) status.Text = "Video export canceled."; }
        catch (Exception ex)
        {
            if (!disposed) status.Text = "동영상 내보내기 실패: " + ex.Message;
            Log.Error(ex, "Video export failed: {File}", videoName);
        }
        finally
        {
            exportCancellation.Dispose(); exportCancellation = null;
            if (!disposed) { export.IsEnabled = opened; cancelExport.Visibility = Visibility.Collapsed; }
        }
    }

    internal Task ExportToAsync(string path, bool overwrite, CancellationToken token, IProgress<string> progress = null)
    {
        if (disposed || !opened || !media.NaturalDuration.HasTimeSpan) throw new InvalidOperationException("먼저 영상을 열어 주세요.");
        var tracks = media.HasAudio ? Array.Empty<StudioVideoExportTrack>() : audio.CaptureExportTracks();
        if (!media.HasAudio && tracks.Length == 0) throw new InvalidOperationException("내보낼 오디오를 선택하세요.");
        return StudioVideoExport.SaveAsync(file.FilePath, path, tracks, media.NaturalDuration.TimeSpan.TotalSeconds, overwrite, token, progress);
    }

    private void Suspend()
    {
        timer.Stop();
        if (opened) resume = media.Position;
        playing = false; opened = false;
        audio.Suspend();
        media.Close(); media.Source = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        exportCancellation?.Cancel();
        Suspend(); disposed = true;
        Players.Remove(this);
        audio.Dispose();
        file.Dispose();
    }

    internal static void CloseAll()
    {
        foreach (var player in new List<StudioVideoPreview>(Players)) player.Dispose();
        StudioVideoFile.Cleanup();
    }
}
