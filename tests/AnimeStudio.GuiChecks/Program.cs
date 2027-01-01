using AnimeStudio;
using AnimeStudio.GUI;
using Newtonsoft.Json.Linq;
using System.Reflection;

try
{
    var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
    var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2])); UnityCNManager.SetKey(game.Key);
    using var catalog = new FolderAssetCatalog(game);
    catalog.Build(Path.GetFullPath("artifacts/spine-luxiya-fixture/PGR_Data/StreamingAssets"), false, CancellationToken.None);
    using var session = new CatalogAssetSession(catalog);
    var convert = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.Exporter")!.GetMethod("ExportConvertFile", BindingFlags.Public | BindingFlags.Static)!;
    var root = Path.GetFullPath("artifacts/spine-gui-export-check/" + Guid.NewGuid().ToString("N"));
    foreach (var entry in catalog.FindAssets(e => e.Name.Contains("UiSkinMovieLuxiyaHSV32Role") && e.Type is ClassIDType.MonoBehaviour or ClassIDType.TextAsset, 100))
    {
        var source = session.Load(entry);
        var item = new AssetItem(source) { Text = entry.Name, Container = entry.Container };
        var destination = Path.Combine(root, entry.PathID.ToString());
        if (convert.Invoke(null, new object[] { item, destination, CancellationToken.None }) is not true) throw new Exception("GUI converter skipped Spine: " + entry.Name);
        var manifestPath = Directory.GetFiles(destination, "spine-export.json", SearchOption.AllDirectories).Single();
        var manifest = JObject.Parse(File.ReadAllText(manifestPath));
        if ((string)manifest["SkeletonData"]! != "UiSkinMovieLuxiyaHSV32Role_SkeletonData") throw new Exception("GUI converter exported wrong skeleton");
        var folder = Path.GetDirectoryName(manifestPath)!;
        var data = JObject.Parse(File.ReadAllText(Path.Combine(folder, (string)manifest["Skeleton"]!)));
        if (data["bones"] == null || data["animations"] == null || Directory.GetFiles(folder, "*.png").Length == 0) throw new Exception("GUI exported Unity references only");
        Console.WriteLine($"PASS GUI Convert: {entry.Name} PathID={entry.PathID} -> original skeleton, atlas and PNG");
    }
    Console.WriteLine("OUTPUT " + root);
}
catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
