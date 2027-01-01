using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static AnimeStudio.Hub.StudioCache;

namespace AnimeStudio.Hub;

public partial class CacheWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly string cacheRoot;
    private readonly Dictionary<Kind, (CheckBox Choice, TextBlock UsageLabel)> rows = new();
    private Dictionary<Kind, Usage> sizes = new();
    private bool busy;

    public CacheWindow() : this(Root) { }

    internal CacheWindow(string cacheRoot)
    {
        this.cacheRoot = cacheRoot;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            HubWindow.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        AddRow(Kind.Unity, "Unity 폴더 색인", "폴더를 다시 열 때 사용하는 에셋 목록");
        AddRow(Kind.Animation, "애니메이션 바인딩", "애니메이터와 클립의 본 연결 검사 결과");
        AddRow(Kind.Yuna, "Yuna 패키지 색인", "data.pack의 파일 목록과 위치");
        Loaded += async (_, _) => await RefreshUsage();
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void AddRow(Kind kind, string title, string description)
    {
        var panel = new DockPanel { Margin = new Thickness(14, 12, 14, 13) };
        var label = new TextBlock { Text = "계산 중…", TextAlignment = TextAlignment.Right };
        DockPanel.SetDock(label, Dock.Right);
        panel.Children.Add(label);
        var choice = new CheckBox
        {
            Content = title, Foreground = (Brush)FindResource("Text"), IsEnabled = false,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        choice.Click += (_, _) => UpdateSelection();
        var content = new StackPanel();
        content.Children.Add(choice);
        content.Children.Add(new TextBlock
        {
            Text = description, Foreground = (Brush)FindResource("Muted"), FontSize = 12,
            Margin = new Thickness(20, 4, 0, 0)
        });
        panel.Children.Add(content);
        Categories.Children.Add(panel);
        rows.Add(kind, (choice, label));
    }

    private Kind[] Selected => rows.Where(r => r.Value.Choice.IsChecked == true).Select(r => r.Key).ToArray();

    private void UpdateSelection()
    {
        var selected = Selected;
        SelectAll.IsChecked = selected.Length > 0 && selected.Length == rows.Count(r => r.Value.Choice.IsEnabled);
        DeleteButton.IsEnabled = !busy && selected.Length > 0;
        DeleteButton.Content = selected.Length == 0 ? "선택 삭제" : $"선택 삭제 ({Size(selected.Sum(k => sizes[k].Bytes))})";
        if (selected.Length > 0 && sizes.Values.All(v => v.Errors == 0))
            StatusLabel.Text = $"{selected.Length}개 항목 · 캐시 파일 {selected.Sum(k => sizes[k].Files):N0}개 선택";
        else if (selected.Length == 0 && StatusLabel.Text.EndsWith("개 선택"))
            StatusLabel.Text = "삭제할 항목을 선택하세요.";
    }

    private void SelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in rows.Values)
            row.Choice.IsChecked = row.Choice.IsEnabled && SelectAll.IsChecked == true;
        UpdateSelection();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshUsage();
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private async void DeleteClick(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (busy || selected.Length == 0) return;
        string names = string.Join(", ", selected.Select(k => rows[k].Choice.Content));
        long bytes = selected.Sum(k => sizes[k].Bytes);
        if (MessageBox.Show(this, $"{names}\n\n선택한 캐시 {Size(bytes)}를 삭제할까요?\n다음에 열 때 필요한 캐시가 다시 생성됩니다.",
            "캐시 삭제 확인", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            await RefreshUsage(selected);
    }

    private async Task RefreshUsage(Kind[]? clear = null)
    {
        if (busy) return;
        busy = true;
        RefreshButton.IsEnabled = SelectAll.IsEnabled = DeleteButton.IsEnabled = false;
        foreach (var row in rows.Values) row.Choice.IsEnabled = false;
        StatusLabel.Text = clear == null ? "사용 용량을 확인하고 있습니다…" : "선택한 캐시를 삭제하고 있습니다…";
        var token = lifetime.Token;
        try
        {
            var result = await Task.Run(() =>
            {
                long removed = 0;
                int skipped = 0;
                if (clear != null)
                    foreach (var kind in clear)
                    {
                        var usage = Inspect(cacheRoot, kind, token, clear: true);
                        removed += usage.Bytes;
                        skipped += usage.Errors;
                    }
                var measured = Enum.GetValues<Kind>().ToDictionary(k => k, k => Inspect(cacheRoot, k, token));
                return (measured, removed, skipped);
            }, token);
            if (token.IsCancellationRequested) return;
            sizes = result.measured;
            TotalLabel.Text = $"총 {Size(sizes.Values.Sum(v => v.Bytes))}";
            foreach (var (kind, row) in rows)
            {
                var usage = sizes[kind];
                row.UsageLabel.Text = $"{Size(usage.Bytes)}\n{usage.Files:N0}개";
                row.Choice.IsEnabled = usage.Files > 0;
                if (!row.Choice.IsEnabled || clear != null) row.Choice.IsChecked = false;
            }
            SelectAll.IsEnabled = rows.Values.Any(r => r.Choice.IsEnabled);
            StatusLabel.Text = clear != null ? $"{Size(result.removed)} 삭제 완료" :
                SelectAll.IsEnabled ? "삭제할 항목을 선택하세요." : "저장된 캐시가 없습니다.";
            if (result.skipped > 0) StatusLabel.Text += $" · 사용 중이거나 삭제할 수 없는 항목 {result.skipped:N0}개";
            if (sizes.Values.Any(v => v.Errors > 0)) StatusLabel.Text += " · 일부 항목의 용량을 확인할 수 없습니다.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { StatusLabel.Text = "캐시 확인 실패 · " + ex.Message; }
        finally
        {
            busy = false;
            RefreshButton.IsEnabled = true;
            UpdateSelection();
        }
    }
}
