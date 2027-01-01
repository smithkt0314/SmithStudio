using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private ToolStripTextBox cabMapExtensions;
        private ToolStripTextBox combinedMapExtensions;

        private void InitializeMapBuildFilters()
        {
            cabMapExtensions = AddMapExtensionFilter(buildMapToolStripMenuItem);
            combinedMapExtensions = AddMapExtensionFilter(buildBothToolStripMenuItem);
        }

        private ToolStripTextBox AddMapExtensionFilter(ToolStripItem buildCommand)
        {
            var filter = new ToolStripTextBox
            {
                AccessibleName = "File extensions",
                AutoSize = false,
                Width = 210,
                ToolTipText = "Leave blank for all files, or enter .bundle, .pck, or <none> for extensionless files."
            };
            filter.TextBox.PlaceholderText = "Extensions (blank = all)";
            var items = miscToolStripMenuItem.DropDownItems;
            items.Insert(items.IndexOf(buildCommand), filter);
            return filter;
        }

        private static async Task<string[]> GetCabBuildFiles(string folder, string extensionFilter)
        {
            Logger.Info("Scanning for files...");
            try
            {
                var files = await Task.Run(() => ImportHelper.GetMapBuildFiles(folder, extensionFilter));
                if (files.Length == 0)
                    Logger.Warning("No files match the map build filter.");
                else
                    Logger.Info($"Found {files.Length} files");
                return files;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Logger.Warning($"Could not scan the map folder: {ex.Message}");
                return Array.Empty<string>();
            }
        }
    }
}
