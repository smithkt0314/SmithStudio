using AnimeStudio.Yuna;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AnimeStudio.Hub;

public partial class YunaSpinePreviewControl : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private CancellationTokenSource? frameCancellation;
    private YunaSpinePlayer? player;
    private WriteableBitmap? bitmap;
    private bool playing, updating, rendering, fit, dirty;
    private float zoom = 1, panX, panY;
    private float? seek;
    private Point? lastMouse;
    public Task PendingFrame { get; private set; } = Task.CompletedTask;
    public YunaSpinePlayer? Player => player;
    public bool Playing => playing;
    public event Action<string>? Failed;

    public YunaSpinePreviewControl()
    {
        InitializeComponent(); SpeedBox.ItemsSource = new[] { .25, .5, 1, 1.5, 2 }; SpeedBox.SelectedIndex = 2;
        timer.Tick += (_, _) =>
        {
            if (!rendering && player != null && IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized && (playing || dirty || seek.HasValue || fit)) PendingFrame = DrawFrame();
            else if (!rendering) clock.Restart();
        };
        Viewport.SizeChanged += (_, _) => dirty = true;
        LoopBox.Checked += (_, _) => dirty = true; LoopBox.Unchecked += (_, _) => dirty = true;
        Loaded += (_, _) => { clock.Restart(); timer.Start(); };
        Unloaded += (_, _) => { timer.Stop(); Clear(); };
        IsVisibleChanged += (_, _) => clock.Restart();
    }
    public void Clear()
    {
        frameCancellation?.Cancel(); player = null; playing = false; bitmap = null; FrameImage.Source = null; NodeInfo.Text = "";
        updating = true; AnimationBox.ItemsSource = null; SkinBox.ItemsSource = null; SeekBar.Value = 0; TimeText.Text = "0.00 / 0.00 s"; updating = false;
    }
    public void SetPlayer(YunaSpinePlayer value)
    {
        Clear(); player = value; updating = true;
        AnimationBox.ItemsSource = value.Animations; AnimationBox.SelectedItem = value.Animation;
        SkinBox.ItemsSource = value.Skins; SkinBox.SelectedItem = value.Skin; SkinBox.IsEnabled = value.Skins.Length > 1;
        SeekBar.Maximum = Math.Max(value.Duration, .001); SeekBar.IsEnabled = value.Duration > 0;
        updating = false; playing = value.Animations.Length > 0; PlayButton.Content = playing ? "일시정지" : "재생";
        zoom = 1; panX = panY = 0; seek = 0; fit = true; clock.Restart();
        if (!rendering && IsVisible) PendingFrame = DrawFrame();
    }
    private void AnimationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || player == null) return;
        seek = 0; fit = true; playing = true; PlayButton.Content = "일시정지"; clock.Restart();
    }
    private void SkinChanged(object sender, SelectionChangedEventArgs e) { if (!updating && player != null) fit = true; }
    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!updating && player != null) seek = (float)e.NewValue; }
    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        playing = !playing;
        if (playing && SeekBar.Value >= SeekBar.Maximum - .0001) seek = 0;
        PlayButton.Content = playing ? "일시정지" : "재생"; clock.Restart();
    }
    private void StopPlayback(object sender, RoutedEventArgs e) { playing = false; seek = 0; PlayButton.Content = "재생"; }
    private void FitView(object sender, RoutedEventArgs e) { zoom = 1; panX = panY = 0; fit = true; }
    private void ZoomView(object sender, MouseWheelEventArgs e) { zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.15f : 1 / 1.15f), .05f, 20); dirty = true; e.Handled = true; }
    private void BeginPan(object sender, MouseButtonEventArgs e) { lastMouse = e.GetPosition(Viewport); Viewport.CaptureMouse(); e.Handled = true; }
    private void EndPan(object sender, MouseButtonEventArgs e) { lastMouse = null; Viewport.ReleaseMouseCapture(); }
    private void PanView(object sender, MouseEventArgs e)
    {
        if (lastMouse is not { } last || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Viewport); panX += (float)((point.X - last.X) / Math.Max(Viewport.ActualWidth, 1)); panY += (float)((point.Y - last.Y) / Math.Max(Viewport.ActualHeight, 1)); lastMouse = point; dirty = true;
    }
    private async Task DrawFrame()
    {
        var active = player; if (active == null || rendering) return;
        rendering = true; dirty = false;
        using var cancel = new CancellationTokenSource(); frameCancellation = cancel;
        float elapsed = (float)clock.Elapsed.TotalSeconds; clock.Restart();
        string? animation = AnimationBox.SelectedItem as string, skin = SkinBox.SelectedItem as string;
        float? target = seek; seek = null; bool fitting = fit; fit = false;
        bool advance = playing, loop = LoopBox.IsChecked == true; float speed = (float)(SpeedBox.SelectedItem as double? ?? 1);
        float renderZoom = zoom, renderPanX = panX, renderPanY = panY;
        double ratio = Math.Min(1, Math.Min(1000 / Math.Max(Viewport.ActualWidth, 1), 1000 / Math.Max(Viewport.ActualHeight, 1)));
        int width = Math.Max(1, (int)(Viewport.ActualWidth * ratio)), height = Math.Max(1, (int)(Viewport.ActualHeight * ratio));
        try
        {
            var result = await Task.Run(() =>
            {
                cancel.Token.ThrowIfCancellationRequested();
                if (active.Animation != animation) { active.SetAnimation(animation); fitting = true; target = 0; }
                if (skin != null && active.Skin != skin) { active.SetSkin(skin); fitting = true; }
                active.Loop = loop;
                if (target.HasValue) active.Seek(target.Value); else if (advance) active.Advance(Math.Min(elapsed * speed, .25f));
                if (fitting) active.Fit();
                var pixels = active.Render(width, height, renderZoom, renderPanX * width, renderPanY * height, cancel.Token);
                return (Pixels: pixels, Seconds: active.Seconds, Duration: active.Duration, NodeInfo: active.NodePose);
            }, cancel.Token);
            if (cancel.IsCancellationRequested || !ReferenceEquals(player, active) || !IsVisible) return;
            if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            {
                bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null); FrameImage.Source = bitmap;
            }
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), result.Pixels, width * 4, 0);
            NodeInfo.Text = result.NodeInfo;
            updating = true;
            try { SeekBar.Maximum = Math.Max(result.Duration, .001); SeekBar.IsEnabled = result.Duration > 0; if (!seek.HasValue) SeekBar.Value = result.Seconds; }
            finally { updating = false; }
            TimeText.Text = $"{result.Seconds:0.00} / {result.Duration:0.00} s";
            if (!loop && result.Duration > 0 && result.Seconds >= result.Duration) { playing = false; PlayButton.Content = "재생"; }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(player, active)) { Clear(); Failed?.Invoke("Spine 프리뷰 실패: " + ex.Message); }
        }
        finally { rendering = false; if (ReferenceEquals(frameCancellation, cancel)) frameCancellation = null; }
    }
}
