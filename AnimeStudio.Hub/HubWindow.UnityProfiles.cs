using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AnimeStudio.Hub;

public partial class HubWindow
{
    private static readonly UnityProfileOption KeepUnityProfile = new("현재 Unity 프로필 사용", "", []);
    private UnityProfileOption[] unityProfiles = [];
    private bool refreshingUnity;
    private string preferredUnityType = "", preferredUnityName = "";

    private void InitializeUnityProfiles()
    {
        preferredUnityType = settings.UnityProfileType;
        preferredUnityName = settings.UnityProfileName;
        try
        {
            unityProfiles = UnityProfileCatalog.Read(ToolLauncher.ResolveExecutable(settings.UnityExecutable, "Unity", AppContext.BaseDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            unityProfiles = [];
            StatusText.Text = "Unity 프로필 목록을 읽지 못했습니다. 기존 프로필로 작업 창을 열 수 있습니다.";
        }
        RefreshUnityProfiles();
    }

    private void UnityFilterChanged(object sender, SelectionChangedEventArgs e) { if (ready) RefreshUnityProfiles(); }
    private void UnitySearchChanged(object sender, TextChangedEventArgs e) { if (ready) RefreshUnityProfiles(); }

    private void RefreshUnityProfiles()
    {
        var search = UnitySearchBox.Text.Trim();
        var category = UnityCategoryBox.SelectedIndex switch { 1 => "Hoyo", 2 => "Other", 3 => "Unity", _ => "" };
        var matches = unityProfiles.Where(p => (category.Length == 0 || p.Category == category) &&
            (p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
             p.Variants.Any(v => v.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)))).ToList();
        if (search.Length == 0 && category.Length == 0) matches.Insert(0, KeepUnityProfile);
        refreshingUnity = true;
        try
        {
            UnityGameBox.ItemsSource = matches;
            UnityGameBox.SelectedItem = matches.FirstOrDefault(p => p.Variants.Any(v => v.Type == preferredUnityType && v.DisplayName == preferredUnityName))
                ?? (matches.Count == 1 ? matches[0] : preferredUnityType.Length == 0 && matches.Contains(KeepUnityProfile) ? KeepUnityProfile : null);
        }
        finally { refreshingUnity = false; }
        UnityResultsText.Text = matches.Count == 0 ? "검색 결과가 없습니다. 이름 또는 분류를 변경하세요."
            : $"{matches.Count(p => p != KeepUnityProfile)}개 게임 프로필 · 게임과 버전·지역을 선택하세요.";
        SelectUnityProfile();
    }

    private void UnityGameChanged(object sender, SelectionChangedEventArgs e) { if (!refreshingUnity) SelectUnityProfile(); }

    private void SelectUnityProfile()
    {
        if (UnityVariantBox == null) return;
        refreshingUnity = true;
        try
        {
            var profile = UnityGameBox.SelectedItem as UnityProfileOption;
            UnityVariantBox.ItemsSource = profile?.Variants ?? [];
            UnityVariantBox.SelectedItem = profile?.Variants.FirstOrDefault(v => v.Type == preferredUnityType && v.DisplayName == preferredUnityName)
                ?? profile?.Variants.FirstOrDefault();
            UnityVersionPanel.Visibility = profile?.Variants.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { refreshingUnity = false; }
        RememberUnityVariant();
    }

    private void UnityVariantChanged(object sender, SelectionChangedEventArgs e) => RememberUnityVariant();

    private void RememberUnityVariant()
    {
        if (refreshingUnity || UnityVariantBox == null) return;
        if (UnityVariantBox.SelectedItem is UnityProfileVariant variant)
        { preferredUnityType = variant.Type; preferredUnityName = variant.DisplayName; }
        else if (ReferenceEquals(UnityGameBox.SelectedItem, KeepUnityProfile))
        { preferredUnityType = ""; preferredUnityName = ""; }
        UpdateUnitySelection();
    }

    private void UnityKeyChanged(object sender, RoutedEventArgs e) { if (ready) UpdateUnitySelection(); }

    private void RecoverUnityKey(object sender, RoutedEventArgs e)
    {
        var dialog = new UnityCNRecoveryWindow { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.RecoveredKey)) return;
        UnityKeyBox.Password = dialog.RecoveredKey;
        StatusText.Text = "UnityCN 키를 찾아 사용자 키 입력란에 채웠습니다. 'Unity 작업 창 열기'를 누르세요. 키는 시작 화면에 저장되지 않습니다.";
    }

    private void UpdateUnitySelection()
    {
        if (UnityKeyPanel == null) return;
        var profile = UnityGameBox.SelectedItem as UnityProfileOption;
        var variant = UnityVariantBox.SelectedItem as UnityProfileVariant;
        var custom = variant?.Type == "UnityCNCustomKey";
        UnityKeyPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        UnitySelectionText.Text = profile == null ? "게임 프로필을 선택하세요."
            : variant == null ? "작업 창에 저장된 기존 Unity 프로필을 그대로 사용합니다."
            : profile.Variants.Length > 1 ? $"선택: {profile.Name} · {variant.DisplayName}" : $"선택: {profile.Name}";
        var key = UnityKeyBox.Password.Trim();
        LaunchButton.IsEnabled = settings.Engine switch
        {
            "Unity" => profile != null && (!custom || key.Length is 32 or 48 or 64 && key.All(Uri.IsHexDigit)),
            "Unreal" => ProfileBox.SelectedItem != null,
            _ => true
        };
    }
}
