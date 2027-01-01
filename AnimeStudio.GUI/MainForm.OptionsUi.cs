using System;
using System.Linq;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private void InitializeOptionsUi()
        {
            // Reparent existing commands so checks, persistence and event handlers stay intact.
            optionsToolStripMenuItem.DropDownItems.Clear();
            gameToolStripMenuItem.Text = "CURRENT GAME";
            gameToolStripMenuItem.Font = StudioUi.Strong;
            gameSelect.Text = "Select game profile…";
            gameSelect.ShortcutKeys = Keys.Control | Keys.Shift | Keys.G;
            gameSelect.ToolTipText = "Search games and choose the correct version or region before importing.";
            toolStripMenuItem14.Text = "Unity version override";
            specifyUnityVersion.Size = new System.Drawing.Size(200, 28);
            specifyUnityVersion.ToolTipText = "Leave empty for automatic detection. Example: 2021.3.18f1";
            specifyUnityVersion.TextBox.PlaceholderText = "Automatic (leave empty)";
            editUnityCNKeysToolStripMenuItem.Text = "Manage UnityCN keys…";
            var gameSettings = new ToolStripMenuItem("Game settings");
            gameSettings.DropDownItems.AddRange([toolStripMenuItem14, editUnityCNKeysToolStripMenuItem]);
            var mediaKeys = new ToolStripMenuItem("vgmstream key library…");
            mediaKeys.Click += (_, _) =>
            {
                try
                {
                    using var browser = new VgmKeyBrowser();
                    browser.UseKey += async key =>
                    {
                        if (videoPreviewItem != null) await OpenVideoPreviewAsync(videoPreviewItem, usmKey: key);
                        else StatusStripUpdate("영상 에셋을 선택한 뒤 USM key에 키를 입력하세요.");
                    };
                    browser.ShowDialog(this);
                }
                catch (Exception error) { Logger.Error(error.ToString()); StatusStripUpdate(error.Message); }
            };

            assetLoadingToolStripMenuItem.Enabled = true;
            assetLoadingToolStripMenuItem.Text = "Asset loading";
            assetLoadingToolStripMenuItem.DropDownItems.AddRange([enableResolveDependencies, useBundleContainerNameToolStripMenuItem, skipContainer]);
            enableResolveDependencies.Text = "Resolve asset references";
            enableResolveDependencies.ToolTipText = "Resolve referenced files when needed. The catalog still parses assets on demand.";
            useBundleContainerNameToolStripMenuItem.Text = "Use bundle container names";
            useBundleContainerNameToolStripMenuItem.ToolTipText = "Use container paths supplied by asset bundles for asset names.";
            skipContainer.Text = "Skip container name recovery";
            skipContainer.ToolTipText = "Skip optional name recovery to reduce indexing work. Some asset paths may be unavailable.";

            toolStripMenuItem21.Text = "Preview and asset display";
            toolStripMenuItem21.DropDownItems.Clear();
            toolStripMenuItem21.DropDownItems.AddRange([enablePreview, enableModelPreview, displayInfo,
                new ToolStripSeparator(), modelsOnly, displayAll]);
            enablePreview.Text = "Preview selected assets";
            enableModelPreview.Text = "Automatically preview models";
            enableModelPreview.ToolTipText = "Load a model when selected. Preview selected can still open it explicitly.";
            displayInfo.Text = "Show asset information";
            displayAll.Text = "Show additional asset types";
            var spineVersion = new ToolStripMenuItem("Spine input version");
            foreach (string version in SmithStudio.SpineInputSettings.Versions)
            {
                var choice = new ToolStripMenuItem(SmithStudio.SpineInputSettings.Display(version)) { Tag = version, CheckOnClick = false };
                choice.Click += async (_, _) =>
                {
                    try
                    {
                        SpinePreviewLoader.Input.Select(version);
                        ClearSpinePreview(); StatusStripUpdate("Spine 입력: " + choice.Text);
                        var browser = folderBrowsers.LastOrDefault(b => b.Visible);
                        if (browser != null) await browser.ReloadSpineInput();
                        else if (lastSelectedItem?.Asset is TextAsset or MonoBehaviour) PreviewAsset(lastSelectedItem);
                    }
                    catch (Exception ex) { Logger.Error(ex.ToString()); StatusStripUpdate(ex.Message); }
                };
                spineVersion.DropDownItems.Add(choice);
            }
            spineVersion.DropDownOpening += (_, _) => { foreach (ToolStripMenuItem item in spineVersion.DropDownItems) item.Checked = (string)item.Tag == SpinePreviewLoader.Input.Version; };
            toolStripMenuItem21.DropDownItems.Add(spineVersion);
            var exportSettings = new ToolStripMenuItem("Export settings");
            showExpOpt.Text = "Formats and model options…";
            allowDuplicates.Text = "Allow duplicate export names";
            exportSettings.DropDownItems.AddRange([showExpOpt, allowDuplicates]);
            appThemeToolStripMenuItem.Text = "Appearance";
            specifyTheme.ToolTipText = "System / Dark / Light. Restart to apply the theme throughout the workspace.";
            debugToolStripMenuItem.Text = "Diagnostics";
            var cacheSettings = new ToolStripMenuItem("Cache management…");
            cacheSettings.Click += (_, _) =>
            {
                try
                {
                    var hub = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "SmithStudio.exe"));
                    if (!System.IO.File.Exists(hub))
                        throw new System.IO.FileNotFoundException("SmithStudio 허브에서 설정 · 캐시 관리를 열어 주세요.");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(hub, "--cache-settings")
                        { UseShellExecute = false, WorkingDirectory = System.IO.Path.GetDirectoryName(hub) })?.Dispose();
                }
                catch (Exception ex) { ShowWorkspaceError(ex, "캐시 관리"); }
            };

            optionsToolStripMenuItem.DropDownItems.AddRange([gameToolStripMenuItem, gameSelect, gameSettings,
                mediaKeys, new ToolStripSeparator(), assetLoadingToolStripMenuItem, toolStripMenuItem21, exportSettings,
                appThemeToolStripMenuItem, cacheSettings, new ToolStripSeparator(), debugToolStripMenuItem]);
            void StyleMenu(ToolStripDropDown menu)
            {
                menu.Font = StudioUi.Body;
                menu.BackColor = StudioUi.Surface; menu.ForeColor = StudioUi.Text;
                menu.Renderer = menuStrip1.Renderer;
                menu.ShowItemToolTips = true;
                foreach (ToolStripItem item in menu.Items)
                {
                    item.ForeColor = StudioUi.Text;
                    item.Padding = new Padding(3, 4, 3, 4);
                    if (item is ToolStripMenuItem child && child.HasDropDownItems) StyleMenu(child.DropDown);
                }
            }
            StyleMenu(optionsToolStripMenuItem.DropDown);
            optionsToolStripMenuItem.DropDownOpening += (_, _) =>
            {
                var game = Studio.Game;
                var name = game == null ? "No game selected" : GameSelector.Describe(game);
                // Keep the menu compact; the full region/version remains available on hover.
                gameToolStripMenuItem.Text = name.Length > 46 ? name[..43] + "…" : name;
                gameToolStripMenuItem.ToolTipText = name;
            };
        }
    }
}
