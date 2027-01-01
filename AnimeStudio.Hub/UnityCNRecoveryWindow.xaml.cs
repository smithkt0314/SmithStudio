using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace AnimeStudio.Hub;

public partial class UnityCNRecoveryWindow : Window
{
    private CancellationTokenSource? scan;
    private bool closeRequested;
    public string? RecoveredKey { get; private set; }

    public UnityCNRecoveryWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            HubWindow.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        Closing += (_, e) =>
        {
            if (scan == null) return;
            closeRequested = true;
            scan.Cancel();
            e.Cancel = true;
        };
    }

    private void BrowseBundle(object sender, RoutedEventArgs e) =>
        Browse(BundleBox, "UnityCN 번들 파일 선택", "Unity 번들 (*.bundle;*.bundlefile;*.ab)|*.bundle;*.bundlefile;*.ab|모든 파일 (*.*)|*.*");

    private void BrowseMetadata(object sender, RoutedEventArgs e) =>
        Browse(MetadataBox, "global-metadata.dat 선택", "IL2CPP 메타데이터 (global-metadata.dat;*.dat)|global-metadata.dat;*.dat|모든 파일 (*.*)|*.*");

    private void Browse(TextBox target, string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        var current = target.Text.Trim();
        if (current.Length > 0)
        {
            var directory = Path.GetDirectoryName(current);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory)) dialog.InitialDirectory = directory;
            if (File.Exists(current)) dialog.FileName = Path.GetFileName(current);
        }
        if (dialog.ShowDialog(this) == true) target.Text = dialog.FileName;
    }

    private async void StartRecovery(object sender, RoutedEventArgs e)
    {
        if (scan != null) return;
        var bundlePath = BundleBox.Text.Trim();
        var metadataPath = MetadataBox.Text.Trim();
        if (bundlePath.Length == 0 || !File.Exists(bundlePath)) { StatusText.Text = "번들 파일을 선택하세요."; return; }
        if (metadataPath.Length == 0 || !File.Exists(metadataPath)) { StatusText.Text = "global-metadata.dat를 선택하세요."; return; }

        var cancellation = scan = new CancellationTokenSource();
        RecoveredKey = null;
        UseKeyButton.IsEnabled = false;
        RecoverButton.IsEnabled = false;
        CancelScanButton.IsEnabled = true;
        RawKeysBox.IsEnabled = BundleBox.IsEnabled = MetadataBox.IsEnabled = false;
        BrowseBundleButton.IsEnabled = BrowseMetadataButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        ResultBox.Text = "";
        StatusText.Text = "UnityCN 키를 찾는 중…";
        var updates = new Progress<UnityCNKeyRecoveryProgress>(value =>
        {
            if (!cancellation.IsCancellationRequested && !closeRequested)
                StatusText.Text = $"후보 키 검사 중… {value.KeysChecked:N0}개 ({value.Elapsed.TotalSeconds:0.0} s)";
        });
        try
        {
            var raw = RawKeysBox.IsChecked == true;
            var result = await Task.Run(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath, raw, updates, cancellation.Token), cancellation.Token);
            if (result.Found)
            {
                RecoveredKey = result.HexKey;
                ResultBox.Text = "유효한 키를 찾았습니다." + Environment.NewLine
                    + "ASCII: " + (result.AsciiKey ?? "(출력 불가)") + Environment.NewLine
                    + "Hex: " + result.HexKey + Environment.NewLine + Environment.NewLine
                    + "검사한 후보: " + result.KeysChecked.ToString("N0") + Environment.NewLine
                    + "걸린 시간: " + result.Elapsed.TotalSeconds.ToString("0.000") + " s (" + result.KeysPerSecond.ToString("N0") + "/s)" + Environment.NewLine
                    + "검색 방식: " + (result.RawKeys ? "원시 16바이트 창 (-r)" : "출력 가능 ASCII 연속 구간");
                StatusText.Text = "키를 찾았습니다. '키 사용'을 누르면 시작 화면의 사용자 키 입력란에 채워집니다.";
                UseKeyButton.IsEnabled = true;
            }
            else
            {
                ResultBox.Text = "일치하는 키를 찾지 못했습니다." + Environment.NewLine + Environment.NewLine
                    + "검사한 후보: " + result.KeysChecked.ToString("N0") + Environment.NewLine
                    + "걸린 시간: " + result.Elapsed.TotalSeconds.ToString("0.000") + " s (" + result.KeysPerSecond.ToString("N0") + "/s)" + Environment.NewLine
                    + "검색 방식: " + (result.RawKeys ? "원시 16바이트 창 (-r)" : "출력 가능 ASCII 연속 구간");
                StatusText.Text = "일치하는 키를 찾지 못했습니다. 다른 번들 파일이나 원시 키 모드로 다시 시도해 보세요.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "키 검사를 취소했습니다.";
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
        }
        finally
        {
            scan = null;
            cancellation.Dispose();
            Progress.Visibility = Visibility.Collapsed;
            RecoverButton.IsEnabled = true;
            CancelScanButton.IsEnabled = false;
            RawKeysBox.IsEnabled = BundleBox.IsEnabled = MetadataBox.IsEnabled = true;
            BrowseBundleButton.IsEnabled = BrowseMetadataButton.IsEnabled = true;
            if (closeRequested) Close();
        }
    }

    private void CancelScan(object sender, RoutedEventArgs e)
    {
        scan?.Cancel();
        StatusText.Text = "검사를 취소하는 중…";
    }

    private void UseKey(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(RecoveredKey)) return;
        DialogResult = true;
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
