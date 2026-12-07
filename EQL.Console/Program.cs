// EqlItems (.NET 10) — pull EverQuest Legends item stats from the EQL Wiki API (eqlwiki.com) into a CSV.
//
// Usage:
//   dotnet run                         # all items (Category:Items, ~11.4k pages)
//   dotnet run -- Ear                  # one category (Ear, Chest, Kunark_Era, ...)
//   dotnet run -- Items items.csv      # choose output file
//   dotnet run -- effects              # read items.csv, fetch each effect's spell page -> effects.csv
//   dotnet run -- effects items.csv effects.csv
//
// How it works:
//   - generator=categorymembers lists pages in a category, 50 at a time
//   - prop=revisions returns each page's wikitext in the same call
//   - each item page uses {{Itempage ... |statsblock = ... |focus_effect = ...}}; the statsblock is plain text
//     ("AC: 5", "STR: +4 DEX: +9", "Slot: EAR") which ParseStats turns into fields
//   - each item's era ({{Classic Era}}, {{Kunark Era}}, {{Velious Era}}, ...) goes in the era column, and
//     "available" says whether that era is in EverQuest Legends yet. That comes from the wiki's own
//     Template:PageEra, which marks each era "in" or "out" of the game, so re-running picks up new expansions.
//   - effects are split by type into proc / worn / click columns, and focus effects
//     (e.g. "Improved Damage I", "Wind Resonance 14") go in the focus column
//   - follows the API "continue" token until the category is exhausted
//
// Be polite: one request at a time with a pause, a descriptive User-Agent, and cache the CSV.

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

const string Api = "https://eqlwiki.com/api.php";
const string UserAgent = "MSACS506-EQL-GearOptimizer/1.0 (student project; contact: dpgosche@example.com)";
var delay = TimeSpan.FromMilliseconds(500);

if (args.Length > 0 && args[0].Equals("effects", StringComparison.OrdinalIgnoreCase))
{
    await ScrapeEffects(args.Length > 1 ? args[1] : "items.csv", args.Length > 2 ? args[2] : "effects.csv");
    return;
}

string category = args.Length > 0 ? args[0] : "Items";
string outFile = args.Length > 1 ? args[1] : category.ToLowerInvariant() + ".csv";

string[] columns =
{
    "name","slot","class","race","size","AC","HP","MANA","END",
    "STR","STA","AGI","DEX","WIS","INT","CHA",
    "SV MAGIC","SV FIRE","SV COLD","SV POISON","SV DISEASE",
    "Haste","DMG","delay","skill","WT","effect","proc","worn","click","focus","flags","era","available"
};

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

await using var writer = new StreamWriter(outFile, false, new UTF8Encoding(false));
await writer.WriteLineAsync(string.Join(",", columns.Select(Csv)));

var eras = await LoadEraRules(http);
Console.Error.WriteLine($"Eras in EverQuest Legends now: {string.Join(", ", eras.InGame.Where(kv => kv.Value).Select(kv => kv.Key))}");

var cont = new Dictionary<string, string>();
int count = 0;
do
{
    var query = new Dictionary<string, string>
    {
        ["action"] = "query",
        ["generator"] = "categorymembers",
        ["gcmtitle"] = "Category:" + category.Replace(' ', '_'),
        ["gcmnamespace"] = "0",
        ["gcmlimit"] = "50",
        ["prop"] = "revisions",
        ["rvprop"] = "content",
        ["rvslots"] = "main",
        ["format"] = "json",
        ["formatversion"] = "2",
        ["maxlag"] = "5",
    };
    foreach (var kv in cont) query[kv.Key] = kv.Value;

    using var doc = await ApiGet(http, query);
    var root = doc.RootElement;

    if (root.TryGetProperty("query", out var q) && q.TryGetProperty("pages", out var pages))
    {
        foreach (var page in pages.EnumerateArray())
        {
            string wt = page.TryGetProperty("revisions", out var revs)
                ? revs[0].GetProperty("slots").GetProperty("main").GetProperty("content").GetString() ?? ""
                : "";
            var block = ExtractStatsBlock(wt);
            if (block is null) continue; // not an item page

            var item = ParseStats(block);
            item["name"] = page.GetProperty("title").GetString() ?? "";
            AddTemplateFocus(item, wt);
            var era = FindEra(wt, eras.TemplateToEra);
            item["era"] = era ?? "";
            // No era tag on the page: assume it's in the game (most untagged pages are classic items).
            item["available"] = era is null || eras.InGame.GetValueOrDefault(era) ? "1" : "0";
            await writer.WriteLineAsync(string.Join(",",
                columns.Select(c => Csv(item.TryGetValue(c, out var v) ? v : ""))));
            count++;
        }
    }
    Console.Error.Write($"\r{count} items...");

    cont = new Dictionary<string, string>();
    if (root.TryGetProperty("continue", out var c2))
        foreach (var p in c2.EnumerateObject()) cont[p.Name] = p.Value.ToString();

    await Task.Delay(delay);
} while (cont.Count > 0);

Console.Error.WriteLine($"\nWrote {count} items to {outFile}");

// ---------------- helpers ----------------

/// Reads the wiki's era rules: which template means which era (Template:Kunark Era -> "kunark"),
/// and which eras are in EverQuest Legends now (Template:PageEra's "kunark = out" switch).
static async Task<(Dictionary<string, string> TemplateToEra, Dictionary<string, bool> InGame)> LoadEraRules(HttpClient http)
{
    var templateToEra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var inGame = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    using (var doc = await ApiGet(http, new Dictionary<string, string>
    {
        ["action"] = "query", ["prop"] = "revisions", ["rvprop"] = "content", ["rvslots"] = "main",
        ["titles"] = "Template:PageEra", ["format"] = "json", ["formatversion"] = "2",
    }))
    {
        var wt = doc.RootElement.GetProperty("query").GetProperty("pages")[0]
                    .GetProperty("revisions")[0].GetProperty("slots").GetProperty("main").GetProperty("content").GetString() ?? "";
        foreach (Match m in Regex.Matches(wt, @"\|\s*([A-Za-z][A-Za-z ]*?)\s*=\s*(in|out)\b"))
            inGame[m.Groups[1].Value.Trim()] = m.Groups[2].Value == "in";
    }

    // Every era template, following redirects (e.g. "EpicQuests Era" -> "Epics Era").
    using (var doc = await ApiGet(http, new Dictionary<string, string>
    {
        ["action"] = "query", ["generator"] = "categorymembers", ["gcmtitle"] = "Category:Era_Templates",
        ["gcmlimit"] = "100", ["prop"] = "revisions", ["rvprop"] = "content", ["rvslots"] = "main",
        ["format"] = "json", ["formatversion"] = "2",
    }))
    {
        var redirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateArray())
        {
            if (!page.TryGetProperty("revisions", out var revs)) continue;
            var name = page.GetProperty("title").GetString()!.Replace("Template:", "");
            var wt = revs[0].GetProperty("slots").GetProperty("main").GetProperty("content").GetString() ?? "";
            var pe = Regex.Match(wt, @"\{\{\s*PageEra\s*\|\s*([^|}]+)");
            if (pe.Success) templateToEra[name] = pe.Groups[1].Value.Trim().ToLowerInvariant();
            var rd = Regex.Match(wt, @"#redirect\s*\[\[\s*Template:([^\]]+)\]\]", RegexOptions.IgnoreCase);
            if (rd.Success) redirects[name] = rd.Groups[1].Value.Trim();
        }
        foreach (var (from, to) in redirects)
            if (templateToEra.TryGetValue(to, out var key)) templateToEra[from] = key;
    }
    // "Kunark Era Inline", "Kunark Era Short", "Kunark Short" -> same era as "Kunark Era"
    foreach (var (name, key) in templateToEra.ToList())
        foreach (var suffix in new[] { " Inline", " Short" })
            templateToEra.TryAdd(name + suffix, key);
    return (templateToEra, inGame);
}

/// The first era template on an item page, e.g. "{{Kunark Era}}" -> "kunark". Null when there's none.
static string? FindEra(string wikitext, Dictionary<string, string> templateToEra)
{
    foreach (Match m in Regex.Matches(wikitext, @"\{\{\s*([A-Za-z][A-Za-z ]*?)\s*\}\}"))
        if (templateToEra.TryGetValue(m.Groups[1].Value.Trim(), out var era)) return era;
    return null;
}

/// Reads items.csv, collects every proc / worn / click effect name, fetches each one's spell page,
/// and writes effects.csv: name, spell_type, duration, description, slots (the effect rows, "; "-separated).
async Task ScrapeEffects(string itemsCsv, string effectsCsv)
{
    var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    using (var reader = new StreamReader(itemsCsv, Encoding.UTF8))
    {
        var rows = ReadCsv(reader).ToList();
        var header = rows[0];
        var effectCols = new[] { "proc", "worn", "click", "effect" }
            .Select(c => Array.FindIndex(header, h => h.Equals(c, StringComparison.OrdinalIgnoreCase)))
            .Where(i => i >= 0).ToArray();
        foreach (var r in rows.Skip(1))
            foreach (var i in effectCols.Where(i => i < r.Length))
                foreach (var e in r[i].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var paren = e.IndexOf(" (", StringComparison.Ordinal);
                    var name = (paren >= 0 ? e[..paren] : e).Trim();
                    var pipe = name.LastIndexOf('|');
                    if (pipe >= 0) name = name[(pipe + 1)..].Trim();
                    if (name.Length > 0) names.Add(name);
                }
    }
    Console.Error.WriteLine($"{names.Count} distinct effects in {itemsCsv}");

    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    await using var writer = new StreamWriter(effectsCsv, false, new UTF8Encoding(false));
    await writer.WriteLineAsync("name,spell_type,duration,description,slots");

    int done = 0, found = 0;
    foreach (var batch in names.Chunk(50))
    {
        using var doc = await ApiGet(http, new Dictionary<string, string>
        {
            ["action"] = "query", ["prop"] = "revisions", ["rvprop"] = "content", ["rvslots"] = "main",
            ["redirects"] = "1", ["titles"] = string.Join("|", batch),
            ["format"] = "json", ["formatversion"] = "2", ["maxlag"] = "5",
        });
        var q = doc.RootElement.GetProperty("query");

        // Map redirected / normalized titles back to the names used on items.
        var alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var listName in new[] { "normalized", "redirects" })
            if (q.TryGetProperty(listName, out var list))
                foreach (var m in list.EnumerateArray())
                {
                    var from = m.GetProperty("from").GetString()!; var to = m.GetProperty("to").GetString()!;
                    alias[to] = alias.TryGetValue(from, out var orig) ? orig : from;
                }

        foreach (var page in q.GetProperty("pages").EnumerateArray())
        {
            if (!page.TryGetProperty("revisions", out var revs)) continue;
            var title = page.GetProperty("title").GetString() ?? "";
            var name = alias.TryGetValue(title, out var a) ? a : title;
            var wt = revs[0].GetProperty("slots").GetProperty("main").GetProperty("content").GetString() ?? "";
            string Field(string f) => CleanWiki(Regex.Match(wt, @"\|\s*" + f + @"\s*=\s*([^\n]*)").Groups[1].Value);
            var slots = string.Join("; ", Regex.Matches(wt, @"SpellSlotRow\s*\|\s*\d+\s*\|\s*([^}]*)\}\}")
                                               .Select(m => CleanWiki(m.Groups[1].Value)).Where(x => x.Length > 0));
            await writer.WriteLineAsync(string.Join(",", new[] { name, Field("spell_type"), Field("duration"), Field("description"), slots }.Select(Csv)));
            found++;
        }
        done += batch.Length;
        Console.Error.Write($"\r{done}/{names.Count} effects looked up, {found} found...");
        await Task.Delay(delay);
    }
    Console.Error.WriteLine($"\nWrote {found} effects to {effectsCsv}");
}

/// Minimal CSV reader (quoted fields, doubled quotes).
static IEnumerable<string[]> ReadCsv(TextReader reader)
{
    var row = new List<string>(); var field = new StringBuilder(); bool inQuotes = false; int c;
    while ((c = reader.Read()) != -1)
    {
        char ch = (char)c;
        if (inQuotes)
        {
            if (ch == '"') { if (reader.Peek() == '"') { field.Append('"'); reader.Read(); } else inQuotes = false; }
            else field.Append(ch);
        }
        else if (ch == '"') inQuotes = true;
        else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
        else if (ch == '\n') { row.Add(field.ToString()); field.Clear(); yield return row.ToArray(); row.Clear(); }
        else if (ch != '\r') field.Append(ch);
    }
    if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); yield return row.ToArray(); }
}

static async Task<JsonDocument> ApiGet(HttpClient http, Dictionary<string, string> query)
{
    var url = Api + "?" + string.Join("&",
        query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));

    for (int attempt = 1; attempt <= 3; attempt++)
    {
        try
        {
            var resp = await http.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var err) &&
                    err.TryGetProperty("code", out var code) && code.GetString() == "maxlag")
                {
                    doc.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(5));
                    continue;
                }
                return doc;
            }
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
        await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
    }
    throw new Exception("API request failed: " + url);
}

/// Pull the |statsblock = ... value out of the {{Itempage}} template.
static string? ExtractStatsBlock(string wikitext)
{
    var m = Regex.Match(wikitext, @"\|statsblock\s*=(.*?)\n\|", RegexOptions.Singleline);
    return m.Success ? m.Groups[1].Value : null;
}

/// "[[Spirit Tap|<span class='itemeff'>Spirit Tap</span>]]" -> "Spirit Tap"
static string CleanWiki(string s)
{
    s = Regex.Replace(s, @"\[\[(?:[^\]|]*\|)?([^\]]*)\]\]", "$1");
    s = Regex.Replace(s, @"^[^|]*\|", "");
    s = Regex.Replace(s, "<[^>]+>", "");
    return WebUtility.HtmlDecode(s).Trim();
}

/// Parse the free-text stats block into field -> value.
static Dictionary<string, string> ParseStats(string block)
{
    var o = new Dictionary<string, string>(StringComparer.Ordinal);
    var text = Regex.Replace(block, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
    var labels = new (string Label, string Key)[] { ("Slot", "slot"), ("Class", "class"), ("Race", "race") };
    var effects = new List<string>();
    var foci = new List<string>();
    bool seenSlot = false;

    foreach (var raw in text.Split('\n'))
    {
        var line = raw.Trim();
        if (line.Length == 0) continue;

        var lbl = labels.FirstOrDefault(l => line.StartsWith(l.Label + ":", StringComparison.OrdinalIgnoreCase));
        if (lbl.Label is not null)
        {
            o[lbl.Key] = CleanWiki(line[(lbl.Label.Length + 1)..]);
            if (lbl.Key == "slot") seenSlot = true;
            continue;
        }

        // "Focus Effect: [[Pet_Guide#...|Servant of Air]]" — check before "Effect:"
        var focusLine = Regex.Match(line, @"^Focus(?: Effect)?:\s*(.+)$", RegexOptions.IgnoreCase);
        if (focusLine.Success)
        {
            foci.Add(CleanWiki(focusLine.Groups[1].Value));
            continue;
        }
        // Every "Effect:" line (an item can have a proc and a click, for example)
        if (line.StartsWith("Effect:", StringComparison.OrdinalIgnoreCase))
        {
            var e = CleanWiki(line["Effect:".Length..]);
            if (e.Length > 0) effects.Add(e);
            continue;
        }

        var sk = Regex.Match(line, @"^Skill:\s*(.+?)\s+Atk Delay:\s*(\d+)", RegexOptions.IgnoreCase);
        if (sk.Success)
        {
            o["skill"] = sk.Groups[1].Value;
            o["delay"] = sk.Groups[2].Value;
            line = line[sk.Length..];
        }

        // Flags line before "Slot:": old style "MAGIC ITEM  LORE ITEM" or new style "Lore Equipped, No Trade, Quest"
        if (!seenSlot && !line.Contains(':'))
        {
            var f = Regex.Replace(line.Replace(",", " "), @"\s+", " ").ToUpperInvariant();
            o["flags"] = o.TryGetValue("flags", out var prev) ? prev + " " + f : f;
            continue;
        }

        // Size is a word, not a number — pull it out first so it doesn't glue onto the next label
        var size = Regex.Match(line, @"Size:\s*([A-Za-z]+)");
        if (size.Success)
        {
            o["size"] = size.Groups[1].Value.ToUpperInvariant();
            line = line.Remove(size.Index, size.Length);
        }

        // Numeric stats: "AC: 5", "STR: +4 DEX: +9", "SV MAGIC: +10", "Haste: +27%", "WT: 0.1"
        foreach (Match m in Regex.Matches(line, @"([A-Za-z][A-Za-z ]*?):\s*([+-]?\d+(?:\.\d+)?)%?"))
        {
            var val = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            o[NormalizeStatName(m.Groups[1].Value)] = val.ToString(CultureInfo.InvariantCulture);
        }
    }

    // Effects: all of them in "effect", and sorted by type into proc / worn / click.
    if (effects.Count > 0)
    {
        o["effect"] = string.Join("; ", effects);
        foreach (var e in effects)
        {
            var key = EffectKind(e);
            o[key] = o.TryGetValue(key, out var prev) ? prev + "; " + e : e;
        }
    }
    if (foci.Count > 0) o["focus"] = string.Join("; ", foci);
    return o;
}

/// "(Combat)" / "(Proc)" -> proc, "(Worn)" -> worn, anything clickable or cast -> click.
static string EffectKind(string effect)
{
    var type = Regex.Match(effect, @"\(([^)]*)\)").Groups[1].Value;
    if (Regex.IsMatch(type, @"\b(Combat|Proc)\b", RegexOptions.IgnoreCase)) return "proc";
    if (Regex.IsMatch(type, @"\bWorn\b", RegexOptions.IgnoreCase)) return "worn";
    return "click";
}

/// The page's |focus_effect = ... template field (where most focus effects live).
static void AddTemplateFocus(Dictionary<string, string> item, string wikitext)
{
    var m = Regex.Match(wikitext, @"\|\s*focus_effect\s*=(.*?)(?=\n\s*\||\n?\}\})", RegexOptions.Singleline);
    if (!m.Success) return;
    var focus = CleanWiki(m.Groups[1].Value.Replace("\n", " "));
    if (focus.Length == 0) return;
    if (item.TryGetValue("focus", out var prev))
    {
        if (!prev.Contains(focus, StringComparison.OrdinalIgnoreCase)) item["focus"] = prev + "; " + focus;
    }
    else item["focus"] = focus;
}

/// "SV Fire" -> "SV FIRE", "Str" -> "STR", "haste" -> "Haste" so every page lands in the same CSV column.
static string NormalizeStatName(string name)
{
    name = Regex.Replace(name.Trim(), @"\s+", " ");
    var upper = name.ToUpperInvariant();
    return upper switch
    {
        "HASTE" => "Haste",
        "ATK DELAY" or "DELAY" => "delay",
        _ when upper.StartsWith("SV ") || upper.Length <= 4 => upper,   // AC HP MANA END STR ... DMG WT
        _ => name,
    };
}

static string Csv(string v) =>
    v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
