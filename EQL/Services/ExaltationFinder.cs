using System.Text.RegularExpressions;
using EQL.Models;

namespace EQL.Services
{
    /// Lists the exaltations (effects that can be moved from one item to another) a class trio can use.
    ///
    /// eqlwiki.com/Exaltations: an exaltation keeps its source item's class and slot restrictions, and it
    /// only fits an item whose classes overlap with it. So an effect is usable when its source item can be
    /// worn by at least one of the trio's classes. Slots unlock with the destination item's upgrade level:
    /// Focus at +1, Click at +2, Worn at +3, Proc at +4.
    public static class ExaltationFinder
    {
        public static readonly (string Kind, string Label, int Tier)[] Kinds =
        {
            ("focus", "Focus", 1), ("click", "Click", 2), ("worn", "Worn", 3), ("proc", "Proc", 4),
        };

        public record Source(Item Item, bool Owned, int OwnedTier);

        public record Row(
            string Kind,
            string Name,                // effect name, e.g. "Improved Damage III" or "See Invisible"
            string Detail,              // full text from the item, e.g. "(Worn)" or "(Clicky, Casting Time: 3.0) at Level 45"
            int Level,                  // focus: level where it starts to fade; click/proc: required level (0 = none)
            string? Family,             // focus family, e.g. "Spell Damage"
            string? Helps,              // which of the trio's classes it helps (focus only)
            double Value,               // focus value for this trio (0 for other kinds)
            bool BestInFamily,
            bool TwoHandedOnly,         // from a two-hander: makes the destination Primary-only
            List<Source> Sources);

        public static List<Row> Find(
            IEnumerable<Item> items,
            IReadOnlyCollection<string> classes,
            IReadOnlyDictionary<int, int> owned,      // ItemId -> highest tier owned
            string kind, string? query, bool ownedOnly,
            out List<string> skippedFoci)
        {
            var focusPref = new FocusPreference { Classes = classes.ToList(), Bonus = 1 };   // value 1 = full-strength, main-class focus
            var groups = new Dictionary<string, (string Name, string Detail, List<Source> Sources, bool TwoH)>(StringComparer.OrdinalIgnoreCase);
            var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                // The source item must be wearable by at least one class in the trio.
                if (!GameRules.CanUseAny(item.Class, classes) || GameRules.IsTemporary(item)) continue;
                if (!GameRules.IsAvailable(item) && !owned.ContainsKey(item.Id)) continue;   // not in EQ Legends yet

                foreach (var effect in EffectsOfKind(item, kind))
                {
                    var (name, detail) = SplitEffect(effect);
                    if (name.Length == 0) continue;
                    if (kind == "focus")
                    {
                        var info = FocusCatalog.Lookup(name);
                        if (info is not null && focusPref.ValueOf(info) <= 0) { skipped.Add(name); continue; }
                    }
                    var key = name;
                    if (!groups.TryGetValue(key, out var g))
                        g = (name, kind == "focus" ? "" : detail, new List<Source>(), false);
                    g.Sources.Add(new Source(item, owned.ContainsKey(item.Id), owned.TryGetValue(item.Id, out var t) ? t : 0));
                    g.TwoH = g.TwoH || GameRules.IsTwoHanded(item);
                    groups[key] = g;
                }
            }

            var rows = new List<Row>();
            foreach (var g in groups.Values)
            {
                var sources = g.Sources.OrderByDescending(s => s.Owned).ThenBy(s => s.Item.Name).ToList();
                if (ownedOnly && !sources.Any(s => s.Owned)) continue;
                if (!string.IsNullOrWhiteSpace(query) &&
                    !g.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !sources.Any(s => s.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (kind == "focus")
                {
                    var info = FocusCatalog.Lookup(g.Name);
                    rows.Add(new Row(kind, g.Name, info?.Family.Affects ?? "", info?.MaxLevel ?? 0, info?.Family.Key,
                        info is null ? null : FocusCatalog.HelpsWhich(info.Family, classes),
                        info is null ? 0 : focusPref.ValueOf(info), false, g.TwoH, sources));
                }
                else
                {
                    var lvl = Regex.Match(g.Detail, @"at Level (\d+)", RegexOptions.IgnoreCase);
                    rows.Add(new Row(kind, g.Name, g.Detail, lvl.Success ? int.Parse(lvl.Groups[1].Value) : 0,
                        null, null, 0, false, g.TwoH, sources));
                }
            }

            if (kind == "focus")
            {
                // Strongest first within each family, and mark the best one.
                rows = rows.OrderBy(r => r.Family ?? "~").ThenByDescending(r => r.Value).ThenByDescending(r => r.Level).ToList();
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].Family is not null && (i == 0 || rows[i - 1].Family != rows[i].Family))
                        rows[i] = rows[i] with { BestInFamily = true };
            }
            else
            {
                rows = rows.OrderByDescending(r => r.Sources.Any(s => s.Owned)).ThenBy(r => r.Level).ThenBy(r => r.Name).ToList();
            }

            skippedFoci = skipped.OrderBy(x => x).ToList();
            return rows;
        }

        /// The item's effects of one kind. Falls back to sorting the combined Effect text for items
        /// loaded from an older items.csv that had no proc/worn/click columns.
        public static IEnumerable<string> EffectsOfKind(Item item, string kind)
        {
            string? field = kind switch
            {
                "focus" => item.Focus,
                "proc" => item.Proc,
                "worn" => item.Worn,
                "click" => item.Click,
                _ => null,
            };
            if (field is null && kind != "focus" && item.Proc is null && item.Worn is null && item.Click is null && item.Effect is not null)
                return Split(item.Effect).Where(e => KindOf(e) == kind);
            return Split(field);
        }

        private static IEnumerable<string> Split(string? s) =>
            string.IsNullOrWhiteSpace(s) ? Enumerable.Empty<string>()
                : s.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        /// "(Combat)"/"(Proc)" -> proc, "(Worn)" -> worn, anything else -> click (same rule as the scraper).
        public static string KindOf(string effect)
        {
            var type = Regex.Match(effect, @"\(([^)]*)\)").Groups[1].Value;
            if (Regex.IsMatch(type, @"\b(Combat|Proc)\b", RegexOptions.IgnoreCase)) return "proc";
            if (Regex.IsMatch(type, @"\bWorn\b", RegexOptions.IgnoreCase)) return "worn";
            return "click";
        }

        /// "See Invisible (Worn)" -> ("See Invisible", "(Worn)");
        /// "Spirit Tap|<span>Spirit Tap</span> (Charge Clicky, ...)" -> ("Spirit Tap", "(Charge Clicky, ...)").
        public static (string Name, string Detail) SplitEffect(string effect)
        {
            var e = Regex.Replace(effect, "<[^>]+>", "");
            int paren = e.IndexOf(" (", StringComparison.Ordinal);
            var name = paren >= 0 ? e[..paren] : e;
            var detail = paren >= 0 ? e[(paren + 1)..] : "";
            int pipe = name.LastIndexOf('|');
            if (pipe >= 0) name = name[(pipe + 1)..];
            return (name.Trim(), detail.Trim());
        }
    }
}
