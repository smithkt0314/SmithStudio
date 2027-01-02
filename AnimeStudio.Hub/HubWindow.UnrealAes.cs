using System.IO;
using System.Windows;

namespace AnimeStudio.Hub;

public partial class HubWindow
{
    private UnrealAesCandidate? unrealAesCandidate;
    private string unrealAesFolder = "";
    private string unrealAesProfile = "";

    private void FindUnrealKey(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            StatusText.Text = "게임 폴더를 먼저 선택하세요.";
            return;
        }
        var profile = ProfileBox.SelectedValue as string ?? settings.UnrealProfile;
        var dialog = new UnrealAesRecoveryWindow(folder, profile) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedCandidate == null) return;
        var candidate = dialog.SelectedCandidate;
        if (candidate.MainKey.Length > 0) KeyBox.Password = candidate.MainKey;
        unrealAesCandidate = candidate.DynamicKeys.Count > 0 ? candidate : null;
        unrealAesFolder = dialog.GameFolder;
        unrealAesProfile = profile;
        if (candidate.DynamicKeys.Count > 0)
            StatusText.Text = candidate.MainKey.Length > 0
                ? $"AES 키를 찾았습니다. 메인 키와 동적 키 {candidate.DynamicKeys.Count:N0}개를 FModel에 전달합니다."
                : $"동적 키 {candidate.DynamicKeys.Count:N0}개를 찾았습니다. 메인 키가 비어 있어 일부 아카이브만 열릴 수 있습니다.";
        else if (candidate.MainKey.Length > 0)
            StatusText.Text = "AES 키를 찾아 입력란에 채웠습니다. 'Unreal 작업 창 열기'를 누르세요. 키는 시작 화면 설정에 저장되지 않습니다.";
        else
            StatusText.Text = "사용할 AES 키가 없습니다.";
    }

    internal IReadOnlyList<UnrealDynamicKey>? CurrentUnrealDynamicKeys()
    {
        if (unrealAesCandidate == null || unrealAesCandidate.DynamicKeys.Count == 0) return null;
        if (!string.Equals(unrealAesProfile, ProfileBox.SelectedValue as string ?? settings.UnrealProfile, StringComparison.Ordinal)) return null;
        try
        {
            var folder = Path.GetFullPath(FolderBox.Text.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var found = Path.GetFullPath(unrealAesFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return folder.Equals(found, StringComparison.OrdinalIgnoreCase) ? unrealAesCandidate.DynamicKeys : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal void ClearUnrealAesResult()
    {
        unrealAesCandidate = null;
        unrealAesFolder = "";
        unrealAesProfile = "";
    }
}
