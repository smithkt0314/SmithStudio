using System;
using System.Linq;

namespace AnimeStudio.GUI
{
    internal static class UnityLaunchProfile
    {
        internal static Game Consume()
        {
            var type = Environment.GetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_TYPE");
            var name = Environment.GetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_NAME");
            var key = Environment.GetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_KEY")?.Trim();
            Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_TYPE", null);
            Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_NAME", null);
            Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_KEY", null);
            if (string.IsNullOrWhiteSpace(type)) return null;
            var game = GameProfileCatalog.Resolve(type, name);
            if (game == null)
            { Logger.Warning("시작 화면에서 선택한 Unity 프로필을 찾지 못했습니다. 기존 프로필을 유지합니다."); return null; }
            if (game.Type == GameType.UnityCNCustomKey && game is UnityCNGame custom)
            {
                if (key == null || key.Length is not (32 or 48 or 64) || !key.All(Uri.IsHexDigit))
                { Logger.Warning("UnityCN 사용자 키가 유효하지 않아 기존 프로필을 유지합니다."); return null; }
                custom.Key.Key = key;
            }
            return game;
        }
    }
}
