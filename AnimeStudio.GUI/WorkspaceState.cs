using System;
using System.Drawing;
using System.IO;
using Newtonsoft.Json;

namespace AnimeStudio.GUI
{
    internal sealed class WorkspaceState
    {
        public int Version { get; set; } = 1;
        public Rectangle Bounds { get; set; }
        public bool Maximized { get; set; }
        public double SplitRatio { get; set; } = .49;
        public int ClipWidth { get; set; } = 310;
        public bool ShowLog { get; set; }
        public int LogHeight { get; set; } = 200;
        public string ExportDirectory { get; set; }

        internal static string StatePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "Workspace.json");
        internal static WorkspaceState Read(string path)
        {
            if (!File.Exists(path)) return null;
            var state = JsonConvert.DeserializeObject<WorkspaceState>(File.ReadAllText(path));
            if (state == null || state.Version != 1) throw new InvalidDataException("지원하지 않는 작업 화면 저장 형식입니다.");
            return state;
        }
        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(this, Formatting.Indented));
            File.Move(temporary, path, overwrite: true);
        }
    }

}
