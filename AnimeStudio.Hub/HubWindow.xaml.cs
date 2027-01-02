using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace AnimeStudio.Hub;

public partial class HubWindow : Window
{
    private readonly string settingsPath;
    private readonly HubSettings settings;
    private readonly Dictionary<string, Process> sessions = new();
    private bool ready;
    private YunaWindow? yunaWindow;

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public HubWindow() : this(Path.Combine(HubSettings.DataDirectory, "settings.json")) { }

    public HubWindow(string settingsPath)
    {
        this.settingsPath = settingsPath;
        settings = HubSettings.Load(settingsPath);
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        FolderBox.Text = settings.UnrealFolder;
        YunaFolderBox.Text = settings.YunaFolder;
        MappingBox.Text = settings.MappingPath;
        InitializeUnityProfiles();
        ready = true;
        if (settings.Engine == "Yuna") YunaChoice.IsChecked = true;
        else if (settings.Engine == "Unreal") UnrealChoice.IsChecked = true;
        else UnityChoice.IsChecked = true;
        Closing += (_, _) =>
        {
            CaptureSettings();
            try { settings.Save(settingsPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "설정을 저장하지 못했습니다: " + ex.Message; }
            foreach (var session in sessions.Values) session.Dispose();
        };
    }

    private void ShowCacheSettings(object sender, RoutedEventArgs e)
        => new CacheWindow { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();

    private void CaptureSettings()
    {
        settings.UnrealFolder = FolderBox.Text.Trim();
        settings.YunaFolder = YunaFolderBox.Text.Trim();
        settings.MappingPath = MappingBox.Text.Trim();
        if (ProfileBox.SelectedValue is string unrealProfile)
            settings.UnrealProfile = unrealProfile;
        if (UnityGameBox.SelectedItem is UnityProfileOption)
        {
            var variant = UnityVariantBox.SelectedItem as UnityProfileVariant;
            settings.UnityProfileType = variant?.Type ?? "";
            settings.UnityProfileName = variant?.DisplayName ?? "";
        }
    }

    private void EngineChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var unity = UnityChoice.IsChecked == true;
        var yuna = YunaChoice.IsChecked == true;
        settings.Engine = yuna ? "Yuna" : unity ? "Unity" : "Unreal";
        EngineTitle.Text = yuna ? "Yuna Engine · SmithStudio" : unity ? "Unity · SmithStudio" : "Unreal Engine · FModel";
        EngineDescription.Text = unity ? "Unity 에셋을 탐색하고 프리뷰·내보내기를 시작하세요."
            : "게임 패키지를 연결해 메시, 텍스처, 애니메이션과 오디오를 살펴보세요.";
        UnityPanel.Visibility = unity ? Visibility.Visible : Visibility.Collapsed;
        UnrealPanel.Visibility = !unity && !yuna ? Visibility.Visible : Visibility.Collapsed;
        YunaPanel.Visibility = yuna ? Visibility.Visible : Visibility.Collapsed;
        if (yuna) EngineDescription.Text = "Yuna 패키지의 원본 파일과 이미지를 탐색하고 추출하세요.";
        LaunchButton.Content = yuna ? "Yuna 작업 창 열기" : unity ? "Unity 작업 창 열기" : "Unreal 작업 창 열기";
        ExecutableBrowseButton.Visibility = yuna ? Visibility.Collapsed : Visibility.Visible;
        ExecutableBox.Text = yuna ? "SmithStudio 내장 Yuna 로더" : ToolLauncher.ResolveExecutable(unity ? settings.UnityExecutable : settings.UnrealExecutable,
            settings.Engine, AppContext.BaseDirectory);
        UpdateUnitySelection();
        if (settings.Engine == "Unreal") RefreshUnrealProfiles();
    }

    private void BrowseExecutable(object sender, RoutedEventArgs e)
    {
        if (settings.Engine == "Yuna") return;
        var dialog = new OpenFileDialog { Filter = "실행 파일 (*.exe)|*.exe", FileName = settings.Engine == "Unity" ? "AnimeStudio.GUI.exe" : "FModel.exe" };
        if (dialog.ShowDialog(this) != true) return;
        if (settings.Engine == "Unity") settings.UnityExecutable = dialog.FileName;
        else settings.UnrealExecutable = dialog.FileName;
        ExecutableBox.Text = dialog.FileName;
        if (settings.Engine == "Unity") InitializeUnityProfiles();
        else RefreshUnrealProfiles();
    }

    private void RefreshUnrealProfiles()
    {
        var selected = ProfileBox.SelectedValue as string ?? settings.UnrealProfile;
        try
        {
            ProfileBox.ItemsSource = UnrealProfileCatalog.Read(ExecutableBox.Text);
            ProfileBox.SelectedValue = selected;
            StatusText.Text = ProfileBox.SelectedItem == null
                ? "선택한 FModel에서 사용할 게임 프로필을 골라주세요."
                : "게임 프로필을 선택한 뒤 Unreal 작업 창을 여세요.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidDataException)
        {
            ProfileBox.ItemsSource = null;
            StatusText.Text = "FModel의 게임 프로필을 읽지 못했습니다. CUE4Parse.dll이 있는 통합 실행본을 선택하세요.";
        }
        LaunchButton.IsEnabled = ProfileBox.SelectedItem != null;
    }

    private void UnrealProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && settings.Engine == "Unreal")
            LaunchButton.IsEnabled = ProfileBox.SelectedItem != null;
    }

    private void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "게임 에셋 폴더 선택" };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void BrowseMapping(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Unreal 매핑 (*.usmap;*.jmap;*.jmap.gz)|*.usmap;*.jmap;*.jmap.gz|모든 파일|*.*" };
        if (dialog.ShowDialog(this) == true) MappingBox.Text = dialog.FileName;
    }

    private void ClearMapping(object sender, RoutedEventArgs e) => MappingBox.Clear();
    private void BrowseYunaFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Yuna 게임 설치 폴더 선택" };
        if (Directory.Exists(YunaFolderBox.Text)) dialog.InitialDirectory = YunaFolderBox.Text;
        if (dialog.ShowDialog(this) == true) YunaFolderBox.Text = dialog.FolderName;
    }

    private void Launch(object sender, RoutedEventArgs e)
    {
        string? pendingDynamicFile = null;
        try
        {
            if (settings.Engine == "Yuna")
            {
                CaptureSettings(); settings.Save(settingsPath);
                if (yunaWindow?.IsLoaded == true) { yunaWindow.Activate(); return; }
                yunaWindow = new YunaWindow(settings.YunaFolder); yunaWindow.Show();
                StatusText.Text = "Yuna 작업 창을 열었습니다. 열기를 눌러 패키지를 불러오세요.";
                return;
            }
            if (sessions.TryGetValue(settings.Engine, out var existing))
            {
                if (!existing.HasExited) { StatusText.Text = "이미 열린 작업 창을 사용하세요. 다른 엔진은 동시에 열 수 있습니다."; return; }
                existing.Dispose();
                sessions.Remove(settings.Engine);
            }
            CaptureSettings();
            var dynamicKeys = settings.Engine == "Unreal" ? CurrentUnrealDynamicKeys() : null;
            var start = ToolLauncher.Prepare(settings, AppContext.BaseDirectory, HubSettings.DataDirectory,
                KeyBox.Password, UnityKeyBox.Password, dynamicKeys);
            pendingDynamicFile = start.Environment.TryGetValue("ANIMESTUDIO_DYNAMIC_AES_FILE", out var dynamicPath) &&
                !string.IsNullOrWhiteSpace(dynamicPath) ? dynamicPath : null;
            settings.Save(settingsPath);
            sessions[settings.Engine] = Process.Start(start) ?? throw new IOException("작업 프로그램을 실행하지 못했습니다.");
            pendingDynamicFile = null;
            KeyBox.Clear();
            UnityKeyBox.Clear();
            ClearUnrealAesResult();
            StatusText.Text = settings.Engine == "Unity" ? "Unity 작업 창을 열었습니다. 선택한 프로필로 에셋 폴더를 불러오세요."
                : "Unreal 작업 창을 열었습니다. 키가 필요한 패키지는 FModel의 AES 설정을 확인하세요.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or ArgumentException or BadImageFormatException or InvalidDataException)
        {
            if (pendingDynamicFile is { Length: > 0 })
            {
                try { File.Delete(pendingDynamicFile); }
                catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException) { }
            }
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "작업 창 열기", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
