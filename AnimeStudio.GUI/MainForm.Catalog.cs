using System;
using System.Linq;
using System.Threading.Tasks;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        internal void SetCatalogGame(Game game)
        {
            Studio.Game = game;
            Studio.assetsManager.Game = game;
        }

        internal void LoadMapSelection(AssetsManager.AssetFilterDataItem[] entries, GameType mapGame)
        {
            if (folderBrowsers.Any(b => b.IsBusy)) { StatusStripUpdate("현재 에셋 작업이 끝난 뒤 다시 불러오세요."); return; }
            if (Studio.Game?.Type != mapGame) Studio.Game = GameManager.GetGameByType(mapGame);
            TryOpenCatalog(new CatalogInput(entries.Select(e => e.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                UnityVersion: specifyUnityVersion.Text, Entries: entries.Select(e => new AssetEntry
                { Name = e.Name, Container = e.Container, Source = e.Source, Type = e.Type, PathID = e.PathID, Offset = e.Offset }).ToArray()));
        }

        internal async Task ExportMapEntries(AssetEntry[] entries, GameType mapGame, string destination)
        {
            if (entries.Length == 0) return;
            if (folderBrowsers.Any(b => b.IsBusy)) throw new InvalidOperationException("현재 에셋 작업이 끝난 뒤 다시 내보내세요.");
            if (Studio.Game?.Type != mapGame) Studio.Game = GameManager.GetGameByType(mapGame);
            var input = new CatalogInput(entries.Select(e => e.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                UnityVersion: specifyUnityVersion.Text, Entries: entries);
            if (!TryOpenCatalog(input)) throw new InvalidOperationException("현재 에셋 작업이 끝난 뒤 다시 내보내세요.");
            var browser = folderBrowsers.Last();
            if (!await browser.Ready) throw new InvalidOperationException("선택한 Map 에셋을 읽지 못했습니다.");
            await browser.ExportAssets(ExportFilter.Filtered, ExportType.Convert, destination);
        }
    }
}
