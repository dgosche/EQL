using System.Text.RegularExpressions;

namespace EQL.Services
{
    /// What each focus effect does and which classes it helps, worked out from the limits on its
    /// eqlwiki.com page (Category:Focus_Effects). Example: Improved Damage only touches instant
    /// detrimental spells (nukes); Summoning Haste only touches "Summon Pet" spells (Magician elementals).
    ///
    /// In game only the strongest focus of each kind applies, so foci are grouped into families and
    /// the optimizer counts one per family.
    public static class FocusCatalog
    {
        public record Family(
            string Key,                 // e.g. "Spell Damage"
            string Affects,             // short plain description
            string[] MainClasses,       // classes built around these spells (full value)
            string[] SomeClasses);      // classes with a few such spells (half value)

        public record FocusInfo(string Name, Family Family, int MaxLevel, double Strength);

        // Casters and hybrids, for grouping
        private static readonly string[] PureCasters = { "CLR", "DRU", "SHM", "NEC", "WIZ", "MAG", "ENC" };
        private static readonly string[] Hybrids = { "PAL", "RNG", "SHD", "BST" };

        public static readonly Family[] Families =
        {
            new("Spell Damage", "direct-damage spells (nukes)",
                new[] { "WIZ", "MAG", "DRU" }, new[] { "SHM", "NEC", "CLR", "ENC", "RNG", "SHD", "PAL", "BST" }),
            new("Nuke Mana Cost", "mana cost of direct-damage spells",
                new[] { "WIZ", "MAG", "DRU" }, new[] { "SHM", "NEC", "CLR", "ENC", "RNG", "SHD", "PAL", "BST" }),
            new("DoT Damage", "damage-over-time spells",
                new[] { "NEC", "SHM", "DRU" }, new[] { "SHD", "BST", "ENC", "RNG" }),
            new("DoT Cast Time", "cast time of damage-over-time spells",
                new[] { "NEC", "SHM", "DRU" }, new[] { "SHD", "BST", "ENC", "RNG" }),
            new("DoT Mana Cost", "mana cost of damage-over-time spells",
                new[] { "NEC", "SHM", "DRU" }, new[] { "SHD", "BST", "ENC", "RNG" }),
            new("Healing", "healing spells",
                new[] { "CLR", "DRU", "SHM" }, new[] { "PAL", "RNG", "BST" }),
            new("Buff Duration", "duration of beneficial spells (buffs)",
                new[] { "CLR", "DRU", "SHM", "ENC" }, new[] { "PAL", "RNG", "BST", "MAG", "NEC", "WIZ", "SHD" }),
            new("Buff Cast Time", "cast time of long buffs",
                new[] { "CLR", "DRU", "SHM", "ENC" }, new[] { "PAL", "RNG", "BST", "MAG", "NEC", "WIZ", "SHD" }),
            new("Spell Cast Time", "cast time of all spells",
                PureCasters, Hybrids),
            new("Mana Cost", "mana cost of all spells",
                PureCasters, Hybrids),
            new("Spell Range", "range of spells",
                PureCasters, Hybrids),
            new("Reagents", "chance to keep spell reagents",
                new[] { "NEC", "MAG", "ENC", "WIZ" }, new[] { "CLR", "SHM", "DRU", "SHD" }),
            new("Undead Pet", "summon undead pet spells",
                new[] { "NEC" }, new[] { "SHD" }),
            new("Elemental Pet", "summon pet spells (Magician elementals)",
                new[] { "MAG" }, Array.Empty<string>()),
            new("Elemental Pet Focus", "Magician elemental pet power (Servant of Air/Earth/Fire/Water)",
                new[] { "MAG" }, Array.Empty<string>()),
            new("Lifetaps", "lifetap spells",
                new[] { "NEC", "SHD" }, Array.Empty<string>()),
            new("Brass Songs", "brass instrument bard songs", new[] { "BRD" }, Array.Empty<string>()),
            new("Wind Songs", "wind instrument bard songs", new[] { "BRD" }, Array.Empty<string>()),
            new("String Songs", "stringed instrument bard songs", new[] { "BRD" }, Array.Empty<string>()),
            new("Percussion Songs", "percussion instrument bard songs", new[] { "BRD" }, Array.Empty<string>()),
            new("Regeneration", "health and mana regeneration",
                new[] { "WAR","CLR","PAL","RNG","SHD","DRU","MNK","BRD","ROG","SHM","NEC","WIZ","MAG","ENC","BST","BER" }, Array.Empty<string>()),
        };

        private static Family F(string key) => Families.First(f => f.Key == key);

        // Name pattern -> family. Checked in order.
        private static readonly (Regex Pattern, string Family)[] Patterns =
        {
            (new(@"^(Minor )?Improved Damage|^Gallenite's", RegexOptions.IgnoreCase), "Spell Damage"),
            (new(@"^Jolum's", RegexOptions.IgnoreCase), "Nuke Mana Cost"),
            (new(@"^Burning Affliction", RegexOptions.IgnoreCase), "DoT Damage"),
            (new(@"^Affliction Haste", RegexOptions.IgnoreCase), "DoT Cast Time"),
            (new(@"^Affliction Efficiency", RegexOptions.IgnoreCase), "DoT Mana Cost"),
            (new(@"^Improved Healing", RegexOptions.IgnoreCase), "Healing"),
            (new(@"^Extended Enhancement|^Tavee's", RegexOptions.IgnoreCase), "Buff Duration"),
            (new(@"^Enhancement Haste", RegexOptions.IgnoreCase), "Buff Cast Time"),
            (new(@"^Spell Haste|^Naki's", RegexOptions.IgnoreCase), "Spell Cast Time"),
            (new(@"^Mana Preservation", RegexOptions.IgnoreCase), "Mana Cost"),
            (new(@"^Extended Range", RegexOptions.IgnoreCase), "Spell Range"),
            (new(@"^Reagent Conservation|^Jedah's", RegexOptions.IgnoreCase), "Reagents"),
            (new(@"^Reanimation", RegexOptions.IgnoreCase), "Undead Pet"),
            (new(@"^Summoning (Haste|Efficiency)", RegexOptions.IgnoreCase), "Elemental Pet"),
            (new(@"^Servant of|Elemental", RegexOptions.IgnoreCase), "Elemental Pet Focus"),
            (new(@"^Improved Vampirism|^Lifebite", RegexOptions.IgnoreCase), "Lifetaps"),
            (new(@"^Brass Resonance", RegexOptions.IgnoreCase), "Brass Songs"),
            (new(@"^Wind Resonance", RegexOptions.IgnoreCase), "Wind Songs"),
            (new(@"^String(ed)? Resonance", RegexOptions.IgnoreCase), "String Songs"),
            (new(@"^Percussion Resonance", RegexOptions.IgnoreCase), "Percussion Songs"),
            (new(@"^Heritage of Mistmoore", RegexOptions.IgnoreCase), "Regeneration"),
        };

        // Spell level where each focus starts to fade (from the wiki). Higher = useful longer = better.
        private static readonly Dictionary<string, int> MaxLevels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Minor Improved Damage I"] = 20,
            ["Gallenite's Minor Destruction"] = 34, ["Gallenite's Destruction"] = 52,
            ["Gallenite's Major Destruction"] = 60, ["Gallenite's Chaos"] = 65,
            ["Jolum's Minor Abatement"] = 24, ["Jolum's Abatement"] = 50, ["Jolum's Major Abatement"] = 60, ["Jolum's Superior Abatement"] = 65,
            ["Burning Affliction IV"] = 65,
            ["Tavee's Lesser Diuturnity"] = 16, ["Tavee's Charm of Diuturnity"] = 49, ["Tavee's Greater Diuturnity"] = 60, ["Tavee's Superior Diuturnity"] = 65,
            ["Naki's Lesser Pernicity"] = 29, ["Naki's Charm of Pernicity"] = 51, ["Naki's Greater Pernicity"] = 60, ["Naki's Superior Pernicity"] = 65,
            ["Jedah's Lesser Conservation"] = 12, ["Jedah's Conservation"] = 44, ["Jedah's Greater Conservation"] = 60, ["Jedah's Superior Conservation"] = 65,
            ["Improved Vampirism II"] = 44, ["Improved Vampirism III"] = 55,
        };

        /// Look up one focus by name. Unknown foci return null.
        public static FocusInfo? Lookup(string focusName)
        {
            var name = focusName.Trim();
            var match = Patterns.FirstOrDefault(p => p.Pattern.IsMatch(name));
            if (match.Pattern is null) return null;
            var family = F(match.Family);

            // Bard resonance: strength is the % boost in the name ("Wind Resonance 14" = up to 140%).
            var res = Regex.Match(name, @"Resonance (\d+)$", RegexOptions.IgnoreCase);
            if (res.Success)
            {
                int pct = int.Parse(res.Groups[1].Value) * 10;
                return new FocusInfo(name, family, 0, pct / 100.0);
            }

            int maxLevel = MaxLevels.TryGetValue(name, out var lvl) ? lvl : RomanLevel(name);
            // Strength: how far up in level the focus stays at full power, relative to level 60.
            double strength = maxLevel > 0 ? Math.Min(maxLevel, 65) / 60.0 : 1.0;
            if (name.StartsWith("Minor ", StringComparison.OrdinalIgnoreCase)) strength *= 0.5; // only up to 10%
            return new FocusInfo(name, family, maxLevel, strength);
        }

        /// Roman-numeral foci: I = level 20, II = 44, III = 60, IV = 65 (the wiki's decay levels).
        private static int RomanLevel(string name) =>
            name.Split(' ').LastOrDefault() switch { "I" => 20, "II" => 44, "III" => 60, "IV" => 65, _ => 0 };

        /// All foci on an item (the Focus field can hold several, "; "-separated).
        public static IEnumerable<FocusInfo> OnItem(string? focusField) =>
            string.IsNullOrWhiteSpace(focusField)
                ? Enumerable.Empty<FocusInfo>()
                : focusField.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Select(Lookup).Where(f => f is not null).Select(f => f!);

        /// How much a family matters to a class trio: 1 if any class is built around it,
        /// 0.5 if a class only has a few such spells, 0 if none of the classes can use it.
        public static double ClassWeight(Family family, IEnumerable<string> classCodes)
        {
            var codes = classCodes.ToList();
            if (codes.Any(c => family.MainClasses.Contains(c))) return 1.0;
            if (codes.Any(c => family.SomeClasses.Contains(c))) return 0.5;
            return 0;
        }

        /// Which of the trio's classes a family helps, e.g. "SHD, SHM".
        public static string HelpsWhich(Family family, IEnumerable<string> classCodes) =>
            string.Join(", ", classCodes.Where(c => family.MainClasses.Contains(c) || family.SomeClasses.Contains(c)));
    }
}
