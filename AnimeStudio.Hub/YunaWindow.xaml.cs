using AnimeStudio.Yuna;
using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AnimeStudio.Hub;

public partial class YunaWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    private YunaPackage? package;
    private YunaEntry[] entries = [];
    private readonly HashSet<YunaEntry> selected = [];
    private readonly DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? operation, previewCancellation;
    private Task? workTask, previewTask;
    private readonly HashSet<Task> previews = [];
    private readonly SemaphoreSlim previewGate = new(1);
    private int previewRevision;
    private YunaEntry? previewEntry;
    private bool refreshing, closed;
    private BitmapSource? image;
    private readonly string? cacheDirectory;
    private readonly SmithStudio.SpineInputSettings spineInput = new("Yuna");
    public YunaWindow(string source = "", string? cacheDirectory = null)
    {
        this.cacheDirectory = cacheDirectory;
        InitializeComponent(); SourceBox.Text = source;
        SpineVersionBox.ItemsSource = new[] { new { Value = "Auto", Label = "자동 감지" }, new { Value = "3.8", Label = "Spine 3.8" } };
        SpineVersionBox.SelectedValue = spineInput.Version == "3.8" ? "3.8" : "Auto";
        SpinePreview.Failed += message => { SpinePreview.Visibility = Visibility.Collapsed; PreviewText.Visibility = Visibility.Visible; PreviewText.Text = message; };
        SourceInitialized += (_, _) => { int dark = 1; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int)); };
        TypeBox.ItemsSource = new[] { "모든 형식" }; TypeBox.SelectedIndex = 0;
        filterTimer.Tick += (_, _) => { filterTimer.Stop(); RefreshFiles(); };
        Closed += async (_, _) =>
        {
            closed = true; filterTimer.Stop(); operation?.Cancel(); previewCancellation?.Cancel();
            try { await Task.WhenAll(previews.Append(workTask ?? Task.CompletedTask).ToArray()); } catch { }
            package?.Dispose(); package = null;
        };
    }
    private void SpineVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpineVersionBox.SelectedValue is not string value || value == spineInput.Version) return;
        try
        {
            spineInput.Select(value);
            if (previewEntry?.Type == "SCSP") StartPreview(previewEntry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "Spine 입력 설정 저장 실패: " + ex.Message; }
    }
    private void BrowseSource(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Yuna 패키지 선택", Filter = "Yuna DataPack (data.pack)|data.pack|모든 파일|*.*" };
        try { string source = YunaPackage.ResolveSource(SourceBox.Text); dialog.InitialDirectory = Path.GetDirectoryName(source); } catch (Exception ex) when (ex is IOException or ArgumentException) { }
        if (dialog.ShowDialog(this) == true) SourceBox.Text = dialog.FileName;
    }
    private async void OpenSource(object sender, RoutedEventArgs e) => await OpenPackageAsync();
    public Task<bool> OpenPackageAsync() => Run(async token =>
    {
        previewCancellation?.Cancel(); await Task.WhenAll(previews.ToArray());
        string source = SourceBox.Text.Trim(); StatusText.Text = "Yuna 패키지 색인을 읽는 중…";
        var progress = new Progress<YunaProgress>(p => { if (!closed) { ProgressBar.Value = p.Total == 0 ? 0 : (double)p.Completed / p.Total; StatusText.Text = $"색인 중 · {p.Files:N0}개 파일 · {ProgressBar.Value:P0}"; } });
        YunaPackage? pending = await Task.Run(() => YunaPackage.Open(source, token, progress, cacheDirectory), token);
        try
        {
            token.ThrowIfCancellationRequested(); if (closed) return;
            package?.Dispose(); package = pending; pending = null;
            entries = package.Entries.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray(); selected.Clear();
            refreshing = true;
            TypeBox.ItemsSource = new[] { "모든 형식" }.Concat(entries.Select(f => f.Type).Distinct().OrderBy(t => t)).ToArray(); TypeBox.SelectedIndex = 0;
            SearchBox.Clear(); refreshing = false; RefreshFiles(); ClearPreview();
            StatusText.Text = $"{entries.Length:N0}개 파일 · {package.PartCount}개 분할 파일 · {(package.Cached ? "색인 캐시 사용" : "색인 완료")} · 원본 패키지는 읽기 전용입니다.";
            SourceBox.Text = package.Source;
        }
        finally { pending?.Dispose(); }
    });

    private async Task<bool> Run(Func<CancellationToken, Task> action)
    {
        if (operation != null || closed) return false;
        using var cancellation = new CancellationTokenSource(); operation = cancellation; SetBusy(true);
        try { workTask = action(cancellation.Token); await workTask; return true; }
        catch (OperationCanceledException) { if (!closed) StatusText.Text = "작업을 취소했습니다."; }
        catch (Exception ex) { if (!closed) StatusText.Text = "작업 실패: " + ex.Message; }
        finally { operation = null; workTask = null; if (!closed) SetBusy(false); }
        return false;
    }
    private void SetBusy(bool busy)
    {
        OpenButton.IsEnabled = BrowseButton.IsEnabled = SourceBox.IsEnabled = !busy;
        FilesGrid.IsEnabled = SearchBox.IsEnabled = TypeBox.IsEnabled = !busy;
        CancelButton.IsEnabled = busy; ExportButton.IsEnabled = !busy && selected.Count > 0;
        ConvertButton.IsEnabled = !busy && selected.Any(f => f.Type is "SCSP" or "DB" or "SCT" or "SCT2");
        PngButton.IsEnabled = !busy && image != null;
    }
    private void CancelWork(object sender, RoutedEventArgs e) => operation?.Cancel();
    private void FilterChanged(object sender, TextChangedEventArgs e) { if (!refreshing) { filterTimer.Stop(); filterTimer.Start(); } }
    private void TypeChanged(object sender, SelectionChangedEventArgs e) { if (!refreshing && FilesGrid != null) RefreshFiles(); }
    private void RefreshFiles()
    {
        if (closed) return;
        string search = SearchBox.Text.Trim(), type = TypeBox.SelectedItem as string ?? "모든 형식";
        refreshing = true;
        try
        {
            FilesGrid.ItemsSource = entries.Where(f => (type == "모든 형식" || f.Type == type) && f.Path.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var entry in FilesGrid.Items.OfType<YunaEntry>()) if (selected.Contains(entry)) FilesGrid.SelectedItems.Add(entry);
        }
        finally { refreshing = false; }
        UpdateSelection();
    }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || closed) return;
        foreach (var entry in e.RemovedItems.OfType<YunaEntry>()) selected.Remove(entry);
        foreach (var entry in e.AddedItems.OfType<YunaEntry>()) selected.Add(entry);
        UpdateSelection();
        var active = e.AddedItems.OfType<YunaEntry>().LastOrDefault();
        if (active != null) StartPreview(active);
    }
    private void StartPreview(YunaEntry entry)
    {
        previewEntry = entry; previewCancellation?.Cancel(); previewTask = Preview(entry, ++previewRevision); previews.Add(previewTask); _ = ForgetPreview(previewTask);
    }
    private void ActivatePreviewRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (operation != null || closed) return;
        if (ItemsControl.ContainerFromElement(FilesGrid, e.OriginalSource as DependencyObject) is DataGridRow { IsSelected: true, Item: YunaEntry entry } && entry != previewEntry) StartPreview(entry);
    }
    private async Task ForgetPreview(Task task) { try { await task; } finally { previews.Remove(task); } }
    private void UpdateSelection()
    {
        SelectionText.Text = $"{FilesGrid.Items.Count:N0} / {entries.Length:N0}개 · 총 {selected.Count:N0}개 선택 · 검색 간 선택 유지 · Ctrl / Shift 복수 선택";
        ExportButton.IsEnabled = operation == null && selected.Count > 0;
        ConvertButton.IsEnabled = operation == null && selected.Any(f => f.Type is "SCSP" or "DB" or "SCT" or "SCT2");
    }
    private void ClearSelection(object sender, RoutedEventArgs e) { selected.Clear(); refreshing = true; FilesGrid.SelectedItems.Clear(); refreshing = false; UpdateSelection(); }
    private void ClearPreview()
    {
        SpinePreview.Clear(); SpinePreview.Visibility = Visibility.Collapsed;
        image = null; PreviewImage.Source = null; PreviewText.Text = "파일을 클릭하면 프리뷰를 표시합니다.\nSCSP: Spine 애니메이션 · SCT/SCT2: 이미지\nDB: JSON · 텍스트: 내용 · 그 외: 원본 정보/헤더";
        ImageBackground.Visibility = Visibility.Collapsed; PreviewText.Visibility = Visibility.Visible; PreviewName.Text = "파일을 선택하세요"; PreviewInfo.Text = ""; PreviewInfo.ToolTip = null; PngButton.IsEnabled = false;
    }
    private async Task Preview(YunaEntry entry, int revision)
    {
        using var cancel = new CancellationTokenSource(); previewCancellation = cancel; var archive = package;
        ClearPreview(); PreviewName.Text = entry.Name; PreviewInfo.Text = $"{entry.Path}\n{entry.Size:N0} bytes · {(entry.LooseSource == null ? "패키지" : "외부 리소스")}";
        bool entered = false;
        try
        {
            if (archive == null) return;
            await previewGate.WaitAsync(cancel.Token); entered = true;
            if (entry.Type == "SCSP")
            {
                var player = await Task.Run(() => YunaSpinePlayer.LoadAsync(archive, entry, cancel.Token, spineInput.Version), cancel.Token);
                if (closed || cancel.IsCancellationRequested || revision != previewRevision) return;
                PreviewText.Visibility = Visibility.Collapsed; SpinePreview.Visibility = Visibility.Visible; SpinePreview.SetPlayer(player);
                PreviewInfo.Text = player.IsNodeAnimation
                    ? $"노드 애니메이션 · 본 {player.Data.Bones.Count} · 클립 {player.Animations.Length} · 이미지 없음"
                    : $"Spine {player.Data.Version} · 리더 3.8 · 클립 {player.Animations.Length} · 텍스처 {player.PageCount}";
                PreviewInfo.ToolTip = string.Join('\n', player.TextureNotes.Prepend(entry.Path));
                return;
            }
            var result = await Task.Run(() =>
            {
                byte[] bytes = entry.Type == "DB" ? [] : entry.Type is "SCT" or "SCT2" or "SCSP" ? archive.Read(entry, token: cancel.Token) : archive.ReadPrefix(entry, 131072, cancel.Token);
                if (entry.Type is "SCT" or "SCT2") return (Image: YunaTexture.Decode(bytes), Text: (string?)null);
                if (entry.Type == "DB")
                {
                    string json = YunaDatabase.ConvertToJson(archive, entry, cancel.Token);
                    return (Image: (YunaImage?)null, Text: "DB JSON · 변환 버튼으로 저장\n\n" + json[..Math.Min(json.Length, 131072)] + (json.Length > 131072 ? "\n… 프리뷰 생략" : ""));
                }
                if (entry.Type is "TXT" or "JSON" or "ATLAS" or "XML" or "LUA" or "CSV" or "INI")
                    return (Image: (YunaImage?)null, Text: Encoding.UTF8.GetString(bytes) + (entry.Size > bytes.Length ? "\n… 프리뷰 생략" : ""));
                string note = "원본 추출을 지원하는 파일입니다. 이 형식의 재생·변환 프리뷰는 아직 지원하지 않습니다.";
                return (Image: (YunaImage?)null, Text: note + "\n\n" + BitConverter.ToString(bytes, 0, Math.Min(bytes.Length, 256)).Replace('-', ' '));
            }, cancel.Token);
            if (closed || cancel.IsCancellationRequested || revision != previewRevision) return;
            if (result.Image is { } decoded)
            {
                image = BitmapSource.Create(decoded.Width, decoded.Height, 96, 96, PixelFormats.Bgra32, null, decoded.Bgra, decoded.Width * 4); image.Freeze();
                PreviewImage.Source = image; ImageBackground.Visibility = Visibility.Visible; PreviewText.Visibility = Visibility.Collapsed;
                PreviewInfo.Text += $"\n{decoded.Width} × {decoded.Height}"; PngButton.IsEnabled = operation == null;
            }
            else PreviewText.Text = result.Text;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!closed && revision == previewRevision) PreviewText.Text = "프리뷰 실패: " + ex.Message; }
        finally { if (entered) previewGate.Release(); if (ReferenceEquals(previewCancellation, cancel)) previewCancellation = null; }
    }
    private async void ExportSelected(object sender, RoutedEventArgs e)
    {
        if (package == null || selected.Count == 0) return;
        var dialog = new OpenFolderDialog { Title = "선택한 Yuna 원본 파일 추출 위치" };
        if (dialog.ShowDialog(this) != true) return;
        var archive = package; var files = selected.ToArray();
        await Run(async token =>
        {
            var progress = new Progress<(int Done, int Written, int Skipped)>(p => { if (!closed) { ProgressBar.Value = (double)p.Done / files.Length; StatusText.Text = $"추출 중 {p.Done:N0}/{files.Length:N0} · 저장 {p.Written:N0} · 기존 파일 {p.Skipped:N0}"; } });
            int written = 0, skipped = 0;
            await Task.Run(() =>
            {
                foreach (var entry in files)
                {
                    token.ThrowIfCancellationRequested(); if (archive.Export(entry, dialog.FolderName, token)) written++; else skipped++;
                    if ((written + skipped) % 25 == 0 || written + skipped == files.Length) ((IProgress<(int, int, int)>)progress).Report((written + skipped, written, skipped));
                }
            }, token);
            if (!closed) StatusText.Text = $"추출 완료 · 저장 {written:N0}개 · 기존 파일 건너뛰기 {skipped:N0}개 · {dialog.FolderName}";
        });
    }
    private async void ExportPng(object sender, RoutedEventArgs e)
    {
        if (image == null) return;
        var dialog = new SaveFileDialog { Filter = "PNG 이미지|*.png", FileName = Path.GetFileNameWithoutExtension(PreviewName.Text) + ".png" };
        if (dialog.ShowDialog(this) != true) return;
        var bitmap = image;
        bool saved = await Run(token => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested(); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string pending = dialog.FileName + ".tmp-" + Guid.NewGuid().ToString("N");
            try { using (var file = File.Create(pending)) encoder.Save(file); token.ThrowIfCancellationRequested(); File.Move(pending, dialog.FileName, true); }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }, token));
        if (!closed && saved) StatusText.Text = "PNG 저장 완료: " + dialog.FileName;
    }
}
