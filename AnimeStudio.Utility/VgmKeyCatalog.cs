using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AnimeStudio
{
    public sealed record VgmKeyEntry(string Format, string Game, string Key, string Decimal, string Parameters, string Source, int Line, string Declaration, ulong? NumericKey)
    {
        public string SearchText => $"{Format} {Game} {Key} {Decimal} {Parameters} {Source} {Declaration}" +
            (Game.Contains("Punishing", StringComparison.OrdinalIgnoreCase) ? " PGR 퍼니싱 그레이 레이븐 战双帕弥什" : "");
    }
    public static class VgmKeyCatalog
    {
        public static readonly string[] SourceFiles = { "hca_keys.h", "adx_keys.h", "ahx_keys.h", "fsb_keys.h", "bnsf_keys.h" };
        public static IReadOnlyList<VgmKeyEntry> Load(string directory)
        {
            var result = new List<VgmKeyEntry>();
            foreach (var file in SourceFiles)
            {
                string path = Path.Combine(directory, file);
                if (!File.Exists(path)) continue;
                string array = null, game = "";
                var comments = new List<string>();
                int lineNumber = 0;
                foreach (string line in File.ReadLines(path))
                {
                    lineNumber++; string text = line.Trim();
                    if (text.StartsWith("static const") && text.Contains("_list[]"))
                    { array = text; comments.Clear(); game = ""; continue; }
                    if (text.StartsWith("};")) { array = null; continue; }
                    if (array == null) continue;
                    if (text.StartsWith("//") || text.StartsWith("/*") || text.StartsWith('*'))
                    {
                        // Commented-out initializers are not active vgmstream keys.
                        if (!text.Contains('{')) comments.Add(text.Trim('/', '*', ' '));
                        continue;
                    }
                    if (!text.StartsWith('{') || !text.Contains('}')) continue;
                    int close = text.LastIndexOf('}'); string declaration = text[..(close + 1)];
                    string note = text[(close + 1)..].Trim(' ', ',', '/');
                    if (comments.Count > 0) { game = string.Join(" / ", comments.Where(c => c.Length > 0)); comments.Clear(); }
                    string format = file[..file.IndexOf('_')].ToUpperInvariant();
                    if (format == "ADX") format += array.Contains("adxkey9") ? " 9" : " 8";
                    if (format == "AHX") format += " 8";
                    if (format == "FSB")
                    {
                        var mode = Regex.Match(declaration, @"MODE_\w+").Value;
                        format = mode.Length > 0 ? mode[5..].Replace("FSBS", "FSB 3/4/5") : format;
                    }
                    var tokens = Regex.Matches(declaration, "\"(?:\\\\.|[^\"\\\\])*\"|0x[0-9A-Fa-f]+|\\b[0-9]+[uUlL]*\\b|\\bNULL\\b").Select(m => m.Value).ToArray();
                    if (tokens.Length == 0) continue;
                    ulong? number = null; string value = "", dec = "", parameters = "";
                    if (format == "HCA" || format == "ADX 9")
                    {
                        string literal = tokens[format == "HCA" ? 0 : tokens.Length - 1].TrimEnd('u', 'U', 'l', 'L');
                        number = literal.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                            ? ulong.Parse(literal[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                            : ulong.Parse(literal, CultureInfo.InvariantCulture);
                        value = number.Value.ToString("X16"); dec = number.Value.ToString(CultureInfo.InvariantCulture);
                    }
                    else value = tokens.FirstOrDefault(t => t.StartsWith('"'))?.Trim('"') ?? "";
                    if (format.StartsWith("ADX")) parameters = "start, mult, add: " + string.Join(", ", tokens.Take(3));
                    if (format.StartsWith("FSB")) game = note; else if (note.Length > 0) parameters += (parameters.Length > 0 ? " · " : "") + note;
                    result.Add(new(format, game.Length == 0 ? "Unnamed" : game, value, dec, parameters, file, lineNumber, line.Trim(), number));
                }
            }
            return result;
        }
        public static IEnumerable<VgmKeyEntry> Search(IEnumerable<VgmKeyEntry> entries, string query, string format = null)
        {
            var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(w => w.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? w[2..] : w).ToArray();
            return entries.Where(e => (format == null || e.Format == format) && words.All(w => e.SearchText.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
