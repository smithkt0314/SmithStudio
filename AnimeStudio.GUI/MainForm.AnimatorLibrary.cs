using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private readonly List<RegisteredAnimator> registeredAnimators = new();
        private AnimatorLibrary animatorLibrary;
        internal IReadOnlyList<RegisteredAnimator> RegisteredAnimators => registeredAnimators;

        private static string AnimatorLibraryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "AnimatorLibrary.json");

        private void InitializeAnimatorLibrary()
        {
            try { registeredAnimators.AddRange(JsonConvert.DeserializeObject<List<RegisteredAnimator>>(File.Exists(AnimatorLibraryPath) ? File.ReadAllText(AnimatorLibraryPath) : Properties.Settings.Default.AnimatorLibrary)?.Where(e => e?.Asset?.Type == ClassIDType.Animator && !string.IsNullOrEmpty(e.Folder)) ?? Enumerable.Empty<RegisteredAnimator>()); }
            catch (Exception e) { Logger.Warning("Animator Library: " + e.Message); }
            var menu = new ToolStripMenuItem("Animators");
            menu.Click += (_, _) => ShowAnimatorLibrary(); menuStrip1.Items.Add(menu);
        }

        private void ShowAnimatorLibrary()
        {
            if (animatorLibrary == null || animatorLibrary.IsDisposed) animatorLibrary = new(this);
            if (!animatorLibrary.Visible) animatorLibrary.Show(this);
            animatorLibrary.Activate();
        }

        internal async Task RegisterSelectedAnimators()
        {
            var browser = folderBrowsers.LastOrDefault();
            if (browser == null) throw new InvalidOperationException("폴더 목록에서 등록할 Animator를 먼저 선택하세요.");
            await browser.RegisterSelectedAnimators();
        }

        internal void RegisterAnimators(CatalogInput input, Game game, IEnumerable<CatalogAsset> assets)
        {
            var folder = input.Location;
            int added = 0;
            foreach (var asset in assets.Where(e => e.Type == ClassIDType.Animator))
            {
                if (registeredAnimators.Any(e => e.Asset.PathID == asset.PathID &&
                    e.Game == game.Type && string.Equals(e.Asset.Source, asset.Source, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Asset.SerializedFileName, asset.SerializedFileName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Folder, folder, StringComparison.OrdinalIgnoreCase))) continue;
                registeredAnimators.Add(new(folder, game.Type, asset, input)); added++;
            }
            SaveAnimatorLibrary();
            ShowAnimatorLibrary(); animatorLibrary.RefreshEntries();
            StatusStripUpdate($"Animator Library: {added}개 추가, 총 {registeredAnimators.Count}개.");
        }

        internal void RemoveRegisteredAnimators(IEnumerable<RegisteredAnimator> entries)
        {
            foreach (var entry in entries) registeredAnimators.Remove(entry);
            SaveAnimatorLibrary(); animatorLibrary?.RefreshEntries();
        }

        private void SaveAnimatorLibrary()
        {
            var json = JsonConvert.SerializeObject(registeredAnimators);
            Directory.CreateDirectory(Path.GetDirectoryName(AnimatorLibraryPath));
            var temporary = AnimatorLibraryPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, AnimatorLibraryPath, overwrite: true);
            Properties.Settings.Default.AnimatorLibrary = json;
            Properties.Settings.Default.Save();
        }

        private async Task<FolderBrowser> GetAnimatorBrowser(RegisteredAnimator entry)
        {
            foreach(var active in folderBrowsers.ToArray())await active.WaitForIdleAsync();
            var browser = folderBrowsers.LastOrDefault(b => b.CatalogGameType == entry.Game && (entry.Input != null ? b.Input.SameSource(entry.Input)
                : string.Equals(Path.GetFullPath(b.FolderPath), Path.GetFullPath(entry.Folder), StringComparison.OrdinalIgnoreCase)));
            if (browser == null)
            {
                if (!Directory.Exists(entry.Folder) && !File.Exists(entry.Folder)) throw new DirectoryNotFoundException("등록된 원본 소스가 없습니다: " + entry.Folder);
                Studio.Game = GameManager.GetGames().FirstOrDefault(g => g.Type == entry.Game) ?? Studio.Game;
                if (!TryOpenCatalog(entry.Input ?? new CatalogInput(new[] { entry.Folder }))) throw new InvalidOperationException("원본 에셋 목록을 열 수 없습니다.");
                browser = folderBrowsers.Last();
            }
            if (!await browser.Ready) throw new InvalidOperationException("폴더 목록 생성에 실패했거나 취소됐습니다.");
            await browser.WaitForIdleAsync();
            return browser;
        }

        internal async Task PreviewRegisteredAnimator(RegisteredAnimator entry)
            => await (await GetAnimatorBrowser(entry)).PreviewRegistered(entry);

        internal async Task ExportRegisteredAnimators(IReadOnlyList<RegisteredAnimator> entries)
        {
            using var destination = new FolderBrowserDialog { Description = "Select export folder", UseDescriptionForTitle = true };
            if (destination.ShowDialog(animatorLibrary) != DialogResult.OK) return;
            foreach (var entry in entries)
                await (await GetAnimatorBrowser(entry)).ExportRegistered(entry, destination.SelectedPath);
        }
    }
}
