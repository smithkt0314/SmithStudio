using AnimeStudio;

internal static class VgmKeyChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS keys: " + message); }
        string root = Path.Combine(AppContext.BaseDirectory, "vgmstream", "keys");
        var keys = VgmKeyCatalog.Load(root);
        Console.WriteLine("Keys: " + keys.Count + " / " + string.Join(", ", keys.GroupBy(k => k.Format).Select(g => g.Key + "=" + g.Count())));
        Check(keys.Count > 400 && VgmKeyCatalog.SourceFiles.All(f => keys.Any(k => k.Source == f)), "all five upstream key tables are indexed");
        var pgr = VgmKeyCatalog.Search(keys, "PGR").Single();
        Check(pgr.NumericKey == 0x00DF4ED46995B1BCUL && pgr.Decimal == "62855594017927612", "PGR key preserves exact 64-bit value");
        Check(VgmKeyCatalog.Search(keys, "퍼니싱").Single() == pgr && VgmKeyCatalog.Search(keys, "0x00DF4ED46995B1BC").Single() == pgr, "game alias and hexadecimal search");
        Check(VgmKeyCatalog.Search(keys, "punishing newer", "HCA").Single() == pgr && !VgmKeyCatalog.Search(keys, "punishing", "ADX 8").Any(), "case-insensitive AND search and format filter");
        Check(keys.All(k => File.ReadLines(Path.Combine(root, k.Source)).ElementAt(k.Line - 1).Trim() == k.Declaration), "every entry retains exact source declaration and line");
        Check(keys.Any(k => k.Format == "ADX 8" && k.Key == "karaage" && k.Parameters.Contains("0x49e1")), "ADX strings and XOR triplets stay separate");
        Check(keys.Any(k => k.Game.Contains("Ghost in the Shell") && k.Key.Contains('}')), "FSB punctuation survives parsing");
        Check(!VgmKeyCatalog.Search(keys, "this game does not exist 12345").Any(), "empty search result stays empty");
    }
}
