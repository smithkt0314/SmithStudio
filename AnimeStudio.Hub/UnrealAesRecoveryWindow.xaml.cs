using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace AnimeStudio.Hub;

public partial class UnrealAesRecoveryWindow : Window
{
    private CancellationTokenSource? scan;
    private bool closeRequested;
    private string[] notes = [];

    internal UnrealAesCandidate? SelectedCandidate { get; private set; }
    internal string GameFolder => FolderBox.Text.Trim();
    internal string GameProfile { get; }

    internal UnrealAesRecoveryWindow(string folder, string profile)
    {
        InitializeComponent();
        GameProfile = profile;
        FolderBox.Text = folder;
        ProfileText.Text = string.IsNullOrWhiteSpace(profile) ? "게임 프로필이 선택되지 않았습니다." : "게임 프로필: " + profile;
        UnrealAesFinder.FindStored(folder, out var endpointUrl);
        UrlBox.Text = UnrealAesFinder.KnownPublicKeyUrl(profile, folder) ?? endpointUrl ?? "";
        OnlineBox.IsChecked = UrlBox.Text.Length > 0;
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            HubWindow.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        Closing += (_, args) =>
        {
            if (scan == null) return;
            closeRequested = true;
            scan.Cancel();
            args.Cancel = true;
        };
    }

    private void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "게임 설치 폴더 선택" };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) != true) return;
        var previousPreset = UnrealAesFinder.KnownPublicKeyUrl(GameProfile, FolderBox.Text.Trim()) ?? "";
        var followPreset = string.IsNullOrWhiteSpace(UrlBox.Text) ||
            string.Equals(UrlBox.Text.Trim(), previousPreset, StringComparison.OrdinalIgnoreCase);
        FolderBox.Text = dialog.FolderName;
        if (!followPreset) return;
        UrlBox.Text = UnrealAesFinder.KnownPublicKeyUrl(GameProfile, dialog.FolderName) ?? "";
        OnlineBox.IsChecked = UrlBox.Text.Length > 0;
    }

    private async void StartSearch(object sender, RoutedEventArgs e)
    {
        if (scan != null) return;
        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            StatusText.Text = "게임 폴더를 선택하세요.";
            return;
        }
        var useStored = StoredBox.IsChecked == true;
        var useOnline = OnlineBox.IsChecked == true;
        var scanFiles = ScanBox.IsChecked == true;
        var url = UrlBox.Text.Trim();
        if (!useStored && !useOnline && !scanFiles)
        {
            StatusText.Text = "하나 이상의 검색 방법을 선택하세요.";
            return;
        }
        if (useOnline && url.Length == 0)
        {
            StatusText.Text = "공개 키 목록 URL을 입력하세요.";
            return;
        }

        var cancellation = scan = new CancellationTokenSource();
        notes = [];
        SelectedCandidate = null;
        CandidatesBox.ItemsSource = null;
        DetailBox.Text = "";
        UseKeyButton.IsEnabled = false;
        FindButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        FolderBox.IsEnabled = StoredBox.IsEnabled = ScanBox.IsEnabled = OnlineBox.IsEnabled = UrlBox.IsEnabled = false;
        BrowseFolderButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        StatusText.Text = "AES 키를 찾는 중…";
        var updates = new Progress<UnrealAesProgress>(value =>
        {
            if (!cancellation.IsCancellationRequested && !closeRequested)
                StatusText.Text = FormatProgress(value);
        });
        try
        {
            var outcome = await Task.Run(() => UnrealAesFinder.FindAsync(folder, GameProfile, url,
                useStored, useOnline, scanFiles, updates, cancellation.Token), cancellation.Token);
            notes = outcome.Notes.ToArray();
            CandidatesBox.ItemsSource = outcome.Candidates;
            if (outcome.Candidates.Count > 0)
            {
                CandidatesBox.SelectedIndex = 0;
                UseKeyButton.IsEnabled = true;
                var first = outcome.Candidates[0];
                StatusText.Text = first.Quality is "공개 목록" or "저장됨" or "조합" or "검증됨"
                    ? $"후보 {outcome.Candidates.Count}개를 찾았습니다. 사용할 키를 선택하세요."
                    : $"검증되지 않은 후보 {outcome.Candidates.Count}개만 찾았습니다. pak 인덱스와 대조되지 않았습니다.";
            }
            else
            {
                StatusText.Text = "AES 키를 찾지 못했습니다.";
                DetailBox.Text = notes.Length > 0 ? string.Join(Environment.NewLine, notes) : "표시할 결과가 없습니다.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "AES 키 검색을 취소했습니다.";
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
            DetailBox.Text = error.ToString();
        }
        finally
        {
            scan = null;
            cancellation.Dispose();
            Progress.Visibility = Visibility.Collapsed;
            FindButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            FolderBox.IsEnabled = StoredBox.IsEnabled = ScanBox.IsEnabled = OnlineBox.IsEnabled = UrlBox.IsEnabled = true;
            BrowseFolderButton.IsEnabled = true;
            if (closeRequested) Close();
        }
    }

    private static string FormatProgress(UnrealAesProgress value)
    {
        if (value.FilesTotal <= 0) return value.Stage + "…";
        var bytes = value.BytesTotal > 0
            ? $" · {value.BytesDone / 1024.0 / 1024.0:0.0}/{value.BytesTotal / 1024.0 / 1024.0:0.0} MB"
            : "";
        return $"{value.Stage}… {value.FilesDone:N0}/{value.FilesTotal:N0}{bytes}";
    }

    private void CancelSearch(object sender, RoutedEventArgs e)
    {
        scan?.Cancel();
        StatusText.Text = "검색을 취소하는 중…";
    }

    private void CandidateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesBox.SelectedItem is not UnrealAesCandidate candidate)
        {
            UseKeyButton.IsEnabled = false;
            return;
        }
        UseKeyButton.IsEnabled = true;
        DetailBox.Text = candidate.Detail + (notes.Length > 0
            ? Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, notes)
            : "");
    }

    private void UseKey(object sender, RoutedEventArgs e)
    {
        if (CandidatesBox.SelectedItem is not UnrealAesCandidate candidate) return;
        SelectedCandidate = candidate;
        DialogResult = true;
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
