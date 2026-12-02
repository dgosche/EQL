using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EQL.Services
{
    /// What each proc / worn / click effect does, loaded from effects.csv (made by "EQL.Console effects"),
    /// and how much it is worth to a character, using the same stat weights as gear.
    ///
    /// Effect rows come from the spell pages on eqlwiki.com, e.g.
    ///   "Increase ATK by 10", "Increase Hitpoints by 2 per tick", "Decrease Hitpoints by 132 (L29) to 150 (L35)".
    public class EffectCatalog
    {
        public record Change(string Stat, double Amount, bool PerTick);

        public record EffectInfo(string Name, string SpellType, string Duration, string Description, List<string> Slots, List<Change> Changes)
        {
            /// Detrimental if the wiki says so ("Detrimental", "Direct Damage", "Damage Over Time") or it lowers the target's HP.
            public bool Beneficial =>
                !Regex.IsMatch(SpellType, @"Detrimental|Damage|DoT|Nuke|Debuff", RegexOptions.IgnoreCase)
                && !Changes.Any(c => c.Stat == "HPNow" && c.Amount < 0);
        }

        private readonly string _path;
        private Dictionary<string, EffectInfo> _effects = new(StringComparer.OrdinalIgnoreCase);
        private DateTime _loadedStamp = DateTime.MinValue;
        private readonly object _lock = new();

        public EffectCatalog(IWebHostEnvironment env) : this(Path.Combine(env.ContentRootPath, "App_Data", "effects.csv")) { }

        public EffectCatalog(string path)
        {
            _path = path;
        }

        public string FilePath => _path;

        public int Count { get { Refresh(); return _effects.Count; } }

        public EffectInfo? Get(string name)
        {
            Refresh();
            return _effects.TryGetValue(name.Trim(), out var e) ? e : null;
        }

        /// Saves an uploaded effects.csv and reloads it. Returns the number of effects.
        public async Task<int> SaveAsync(Stream csv)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await using (var f = File.Create(_path)) await csv.CopyToAsync(f);
            lock (_lock) _loadedStamp = DateTime.MinValue;
            return Count;
        }

        private void Refresh()
        {
            if (!File.Exists(_path)) return;
            var stamp = File.GetLastWriteTimeUtc(_path);
            if (stamp == _loadedStamp) return;
            lock (_lock)
            {
                if (stamp == _loadedStamp) return;
                var dict = new Dictionary<string, EffectInfo>(StringComparer.OrdinalIgnoreCase);
                using var reader = new StreamReader(_path, Encoding.UTF8);
                var rows = Csv.Read(reader).ToList();
                if (rows.Count > 1)
                {
                    var h = rows[0].Select(x => x.Trim().ToLowerInvariant()).ToList();
                    int Ix(string n) => h.IndexOf(n);
                    string F(string[] r, int i) => i >= 0 && i < r.Length ? r[i].Trim() : "";
                    foreach (var r in rows.Skip(1))
                    {
                        var name = F(r, Ix("name"));
                        if (name.Length == 0) continue;
                        var slots = F(r, Ix("slots")).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                        dict[name] = new EffectInfo(name, F(r, Ix("spell_type")), F(r, Ix("duration")), F(r, Ix("description")),
                                                    slots, slots.Select(ParseRow).Where(c => c is not null).Select(c => c!).ToList());
                    }
                }
                _effects = dict;
                _loadedStamp = stamp;
            }
        }

        // ---------------- reading effect rows ----------------

        private static readonly (Regex Pattern, string Stat)[] StatPatterns =
        {
            (new(@"\bMax(imum)? Hit ?points\b|\bTotal Hit ?points\b", RegexOptions.IgnoreCase), "HP"),
            (new(@"\bHit ?points\b|\bHP\b", RegexOptions.IgnoreCase), "HPNow"),
            (new(@"\bMax(imum)? Mana\b", RegexOptions.IgnoreCase), "Mana"),
            (new(@"\bMana\b", RegexOptions.IgnoreCase), "ManaNow"),
            (new(@"\bAttack Speed\b|\bHaste\b", RegexOptions.IgnoreCase), "Haste"),
            (new(@"\bATK\b|\bAttack\b", RegexOptions.IgnoreCase), "Atk"),
            (new(@"\bAC\b|\bArmor Class\b", RegexOptions.IgnoreCase), "AC"),
            (new(@"\bSTR\b|\bStrength\b", RegexOptions.IgnoreCase), "Str"),
            (new(@"\bSTA\b|\bStamina\b", RegexOptions.IgnoreCase), "Sta"),
            (new(@"\bAGI\b|\bAgility\b", RegexOptions.IgnoreCase), "Agi"),
            (new(@"\bDEX\b|\bDexterity\b", RegexOptions.IgnoreCase), "Dex"),
            (new(@"\bWIS\b|\bWisdom\b", RegexOptions.IgnoreCase), "Wis"),
            (new(@"\bINT\b|\bIntelligence\b", RegexOptions.IgnoreCase), "Int"),
            (new(@"\bCHA\b|\bCharisma\b", RegexOptions.IgnoreCase), "Cha"),
            (new(@"\bMagic Resist|\bResist Magic|\bMR\b", RegexOptions.IgnoreCase), "SvMagic"),
            (new(@"\bFire Resist|\bResist Fire|\bFR\b", RegexOptions.IgnoreCase), "SvFire"),
            (new(@"\bCold Resist|\bResist Cold|\bCR\b", RegexOptions.IgnoreCase), "SvCold"),
            (new(@"\bPoison Resist|\bResist Poison|\bPR\b", RegexOptions.IgnoreCase), "SvPoison"),
            (new(@"\bDisease Resist|\bResist Disease|\bDR\b", RegexOptions.IgnoreCase), "SvDisease"),
            (new(@"\bAll Resists?\b", RegexOptions.IgnoreCase), "AllResists"),
            (new(@"\bAll Stats\b", RegexOptions.IgnoreCase), "AllStats"),
        };

        /// "Decrease Hitpoints by 132 (L29) to 150 (L35)" -> (HPNow, -150, false).
        /// Uses the highest number in the row (the effect at its top level).
        public static Change? ParseRow(string row)
        {
            var m = Regex.Match(row, @"^(Increase|Decrease)\s+(.+?)\s+by\s+(.*)$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            if (Regex.IsMatch(m.Groups[2].Value, @"\b(Loss|Counter|Movement|Speed of)\b", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(m.Groups[2].Value, @"Attack Speed", RegexOptions.IgnoreCase)) return null;
            var stat = StatPatterns.FirstOrDefault(p => p.Pattern.IsMatch(m.Groups[2].Value)).Stat;
            if (stat is null) return null;

            var amountText = Regex.Replace(m.Groups[3].Value, @"\(L\d+\)|@L\d+|L\d+", "");
            var numbers = Regex.Matches(amountText, @"\d+(\.\d+)?").Select(n => double.Parse(n.Value, CultureInfo.InvariantCulture)).ToList();
            if (numbers.Count == 0) return null;
            double amount = numbers.Max();
            if (m.Groups[1].Value.Equals("Decrease", StringComparison.OrdinalIgnoreCase)) amount = -amount;
            bool perTick = Regex.IsMatch(m.Groups[3].Value, @"per tick", RegexOptions.IgnoreCase);
            return new Change(stat, amount, perTick);
        }

        /// "3 minutes @L1 to 1 hour 0 minutes @L20" -> 600 (seconds, at top level); "Permanent" -> long; "Instant" -> 0.
        public static double DurationSeconds(string duration)
        {
            if (string.IsNullOrWhiteSpace(duration) || duration.Contains("Instant", StringComparison.OrdinalIgnoreCase)) return 0;
            if (duration.Contains("Permanent", StringComparison.OrdinalIgnoreCase)) return 1e6;
            var part = duration.Split(" to ").Last();
            double secs = 0;
            foreach (Match m in Regex.Matches(part, @"(\d+(?:\.\d+)?)\s*(hour|hr|h\b|min|m\b|sec|s\b|tick)", RegexOptions.IgnoreCase))
            {
                double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var unit = m.Groups[2].Value.ToLowerInvariant();
                secs += unit.StartsWith("h") ? n * 3600 : unit.StartsWith("m") ? n * 60 : unit.StartsWith("t") ? n * 6 : n;
            }
            return secs;
        }

        // ---------------- valuing effects ----------------

        /// Worth of an effect to a character with these stat weights.
        ///  worn  : the stat changes it gives (regen per tick counted as 5x).
        ///  click : a self-buff lasting a minute or more is worth half a worn effect (you have to keep clicking it).
        ///  proc  : damage dealt (instant, or per tick x up to 6 ticks) plus debuff points, times the ProcDamage weight.
        public static double Value(EffectInfo e, string kind, IReadOnlyDictionary<string, double> w)
        {
            double W(string k) => w.TryGetValue(k, out var v) ? v : 0;

            double StatValue()
            {
                double s = 0;
                foreach (var c in e.Changes)
                {
                    double a = c.Amount;
                    s += c.Stat switch
                    {
                        "HPNow" when c.PerTick => a * 5 * W("HP"),
                        "ManaNow" when c.PerTick => a * 5 * W("Mana"),
                        "HPNow" or "ManaNow" => 0,                         // one-off heal / mana: not a lasting stat
                        "AllResists" => a * (W("SvMagic") + W("SvFire") + W("SvCold") + W("SvPoison") + W("SvDisease")),
                        "AllStats" => a * (W("Str") + W("Sta") + W("Agi") + W("Dex") + W("Wis") + W("Int") + W("Cha")),
                        _ => a * W(c.Stat),
                    };
                }
                return s;
            }

            switch (kind)
            {
                case "worn":
                    return e.Beneficial ? StatValue() : 0;
                case "click":
                    return e.Beneficial && DurationSeconds(e.Duration) >= 60 ? StatValue() * 0.5 : 0;
                case "proc":
                    if (e.Beneficial) return StatValue() * 0.3;                 // self-buff procs
                    double damage = 0, debuff = 0;
                    foreach (var c in e.Changes)
                    {
                        if (c.Stat == "HPNow" && c.Amount < 0)
                        {
                            double ticks = Math.Min(6, Math.Max(1, DurationSeconds(e.Duration) / 6));
                            damage += -c.Amount * (c.PerTick ? ticks : 1);
                        }
                        else if (c.Amount < 0 && c.Stat is not ("HPNow" or "ManaNow"))
                            debuff += -c.Amount * 0.5;
                    }
                    return (damage + debuff) * W("ProcDamage");
                default:
                    return 0;
            }
        }

        /// Short readable summary of what an effect does, e.g. "+10 ATK, +2 HP/tick".
        public static string Summary(EffectInfo e)
        {
            var parts = e.Changes.Select(c =>
            {
                var label = c.Stat switch { "HPNow" => "HP", "ManaNow" => "Mana", "Atk" => "ATK", _ => c.Stat.ToUpperInvariant() };
                if (c.Stat == "Haste") label = "% haste";
                return (c.Amount >= 0 ? "+" : "") + c.Amount.ToString("0.#") + (c.Stat == "Haste" ? "" : " ") + label + (c.PerTick ? "/tick" : "");
            }).ToList();
            return parts.Count > 0 ? string.Join(", ", parts) : e.Description;
        }
    }
}
