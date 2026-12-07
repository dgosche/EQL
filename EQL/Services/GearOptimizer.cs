using EQL.Models;

namespace EQL.Services
{
    /// Picks the best item for each equipment slot, from what a character owns and from every item
    /// any of its (up to three) classes can use, so the two can be compared slot by slot.
    public static class GearOptimizer
    {
        public record Pick(Item Item, int Tier, double Score);

        public record SlotResult(
            string Slot,
            Pick? Owned,          // best owned item, at the tier the character has it
            double? OwnedAtMax,   // that same item's score at the max tier
            Pick? Best,           // best obtainable item at +0
            double? BestAtMax);   // that item's score at the max tier

        private sealed class Candidate
        {
            public required Item Item { get; init; }
            public int Tier { get; init; }
            public int Uses { get; set; }               // how many slots it can still fill
            public required HashSet<string> Tokens { get; init; }
        }

        public static List<SlotResult> Build(
            IEnumerable<(Item Item, int Tier, int Count)> owned,
            IEnumerable<Item> allItems,
            IReadOnlyCollection<string> classCodes,
            IReadOnlyDictionary<string, double> weights,
            FocusPreference? focus = null)
        {
            // "Best obtainable" only looks at items that are in EverQuest Legends now.
            var usable = allItems.Where(i => GameRules.CanUseAny(i.Class, classCodes) && !GameRules.IsTemporary(i) && GameRules.IsAvailable(i)).ToList();

            var ownedPool = owned
                .Where(o => GameRules.CanUseAny(o.Item.Class, classCodes))
                .Select(o => new Candidate { Item = o.Item, Tier = o.Tier, Uses = Math.Max(1, o.Count), Tokens = GameRules.SlotTokens(o.Item.Slot) })
                .Where(c => c.Tokens.Count > 0)
                .ToList();
            ownedPool.ForEach(c => c.Tokens.Add(GameRules.AnyToken));

            var bestPool = usable
                .Select(i => new Candidate { Item = i, Tier = 0, Uses = GameRules.IsLore(i) ? 1 : 2, Tokens = GameRules.SlotTokens(i.Slot) })
                .Where(c => c.Tokens.Count > 0)
                .ToList();
            bestPool.ForEach(c => c.Tokens.Add(GameRules.AnyToken));

            var ownedPicks = Assign(ownedPool, weights, focus);
            var bestPicks = Assign(bestPool, weights, focus);

            var results = new List<SlotResult>();
            foreach (var (slot, token) in GameRules.EquipSlots)
            {
                bool weapon = token is "PRIMARY" or "SECONDARY" or "RANGE";
                ownedPicks.TryGetValue(slot, out var o);
                bestPicks.TryGetValue(slot, out var b);
                results.Add(new SlotResult(
                    slot,
                    o,
                    o is null ? null : GameRules.Score(o.Item, GameRules.MaxTier, weights, weapon, 0, focus),
                    b,
                    b is null ? null : GameRules.Score(b.Item, GameRules.MaxTier, weights, weapon, 0, focus)));
            }
            return results;
        }

        /// Greedy slot assignment. Handles two-handers (they take Primary and leave Secondary empty)
        /// and items that fit several slots. Not a perfect global optimum, but close for gear.
        private static Dictionary<string, Pick> Assign(List<Candidate> pool, IReadOnlyDictionary<string, double> w, FocusPreference? focus)
        {
            var picks = new Dictionary<string, Pick>();
            int haste = 0; // best haste equipped so far (haste doesn't stack)

            var focusEquipped = new Dictionary<string, double>();   // best focus value per family so far (foci don't stack)
            double ScoreOf(Candidate c, bool weapon) => GameRules.Score(c.Item, c.Tier, w, weapon, haste, focus, focusEquipped);

            Candidate? BestFor(string token, Func<Candidate, bool>? filter = null)
            {
                bool weapon = token is "PRIMARY" or "SECONDARY" or "RANGE";
                return pool.Where(c => c.Uses > 0 && c.Tokens.Contains(token) && (filter?.Invoke(c) ?? true))
                           .Select(c => (c, score: ScoreOf(c, weapon)))
                           .Where(x => x.score > 0)              // leave a slot empty rather than fill it with junk
                           .OrderByDescending(x => x.score)
                           .Select(x => x.c)
                           .FirstOrDefault();
            }
            void Take(string slot, Candidate c, bool weapon)
            {
                c.Uses--;
                picks[slot] = new Pick(c.Item, c.Tier, ScoreOf(c, weapon));
                haste = Math.Max(haste, c.Item.Haste ?? 0);
                if (focus is not null)
                    foreach (var (family, value) in focus.FamilyValues(c.Item))
                        focusEquipped[family] = Math.Max(focusEquipped.GetValueOrDefault(family), value);
            }

            // Weapons first: best 2H alone vs. best 1H primary + best secondary.
            var twoH = BestFor("PRIMARY", c => GameRules.IsTwoHanded(c.Item));
            var oneH = BestFor("PRIMARY", c => !GameRules.IsTwoHanded(c.Item));
            double twoHScore = twoH is null ? double.MinValue : ScoreOf(twoH, true);
            double comboScore = double.MinValue;
            Candidate? off = null;
            if (oneH is not null)
            {
                oneH.Uses--;   // so the off-hand can't be the same single copy
                off = BestFor("SECONDARY", c => !GameRules.IsTwoHanded(c.Item));
                oneH.Uses++;
                comboScore = ScoreOf(oneH, true) + (off is null ? 0 : ScoreOf(off, true));
            }
            if (twoH is not null && twoHScore >= comboScore)
                Take("Primary", twoH, true);
            else if (oneH is not null)
            {
                Take("Primary", oneH, true);
                if (off is not null && off.Uses > 0) Take("Secondary", off, true);
            }
            // No one-hander for the main hand (or nothing better): still use the off hand for a shield/off-hand item.
            if (!picks.ContainsKey("Secondary") && !(picks.TryGetValue("Primary", out var main) && GameRules.IsTwoHanded(main.Item)))
            {
                var shield = BestFor("SECONDARY", c => !GameRules.IsTwoHanded(c.Item));
                if (shield is not null) Take("Secondary", shield, true);
            }

            // Every other slot, scarcest first so multi-slot items aren't wasted.
            foreach (var (slot, token) in GameRules.EquipSlots
                         .Where(s => s.Token is not ("PRIMARY" or "SECONDARY" or GameRules.AnyToken))
                         .OrderBy(s => pool.Count(c => c.Tokens.Contains(s.Token))))
            {
                var c = BestFor(token);
                if (c is not null) Take(slot, c, token == "RANGE");
            }

            // Last, the two Any slots: the best leftover items of any type (stats only, no weapon swing value).
            foreach (var (slot, _) in GameRules.EquipSlots.Where(s => s.Token == GameRules.AnyToken))
            {
                var c = BestFor(GameRules.AnyToken);
                if (c is not null) Take(slot, c, false);
            }
            return picks;
        }

        // ---------------- pets ----------------

        public record PetPick(string Slot, Item Item, int Tier, double Score);

        public record PetResult(
            int SlotCount,                 // pet inventory slots for this class trio
            List<PetPick> Owned,           // best use of owned items the character isn't wearing
            List<PetPick> Best);           // best obtainable items for the pet

        /// Picks up to SlotCount items for the pet. Owned items already chosen for the character
        /// (playerResults) aren't reused. The pet can use items its own classes (petClasses) or the
        /// character's classes can use, one item per slot like a player (two ears, wrists, fingers).
        public static PetResult BuildPet(
            IEnumerable<(Item Item, int Tier, int Count)> owned,
            IEnumerable<Item> allItems,
            IReadOnlyCollection<string> playerClasses,
            IReadOnlyCollection<string> petClasses,
            IReadOnlyDictionary<string, double> petWeights,
            bool petDualWields,
            IEnumerable<SlotResult> playerResults)
        {
            int slots = GameRules.PetSlotCount(playerClasses);
            if (slots == 0) return new PetResult(0, new(), new());

            var canUse = playerClasses.Concat(petClasses).Distinct().ToList();

            // Owned copies left after dressing the character.
            var usedByPlayer = playerResults.Where(r => r.Owned is not null)
                .GroupBy(r => (r.Owned!.Item.Id, r.Owned.Tier))
                .ToDictionary(g => g.Key, g => g.Count());
            var ownedPool = owned
                .Select(o => new Candidate
                {
                    Item = o.Item, Tier = o.Tier,
                    Uses = Math.Max(1, o.Count) - usedByPlayer.GetValueOrDefault((o.Item.Id, o.Tier)),
                    Tokens = GameRules.SlotTokens(o.Item.Slot),
                })
                .Where(c => c.Uses > 0 && c.Tokens.Count > 0 && GameRules.CanUseAny(c.Item.Class, canUse))
                .ToList();

            var bestPool = allItems
                .Where(i => GameRules.CanUseAny(i.Class, canUse) && !GameRules.IsTemporary(i) && GameRules.IsAvailable(i))
                .Select(i => new Candidate { Item = i, Tier = 0, Uses = GameRules.IsLore(i) ? 1 : 2, Tokens = GameRules.SlotTokens(i.Slot) })
                .Where(c => c.Tokens.Count > 0)
                .ToList();

            return new PetResult(slots,
                AssignPet(ownedPool, slots, petWeights, petDualWields),
                AssignPet(bestPool, slots, petWeights, petDualWields));
        }

        /// Greedy: repeatedly give the pet the single item that adds the most, until its slots are full.
        private static List<PetPick> AssignPet(List<Candidate> pool, int slotCount, IReadOnlyDictionary<string, double> w, bool dualWields)
        {
            // Same slots as a player, minus the EQ Legends "Any" slots.
            var open = GameRules.EquipSlots.Where(s => s.Token != GameRules.AnyToken).ToList();
            var picks = new List<PetPick>();
            int haste = 0;

            static bool IsWeapon(Item i) => i.Dmg is > 0 && i.Delay is > 0;

            while (picks.Count < slotCount)
            {
                Candidate? bestC = null; (string Slot, string Token) bestSlot = ("", ""); double bestScore = 0;
                foreach (var c in pool.Where(c => c.Uses > 0))
                {
                    foreach (var slot in open.Where(s => c.Tokens.Contains(s.Token)))
                    {
                        bool weaponSlot = slot.Token is "PRIMARY" or "SECONDARY";   // pets don't use ranged attacks
                        if (slot.Token == "PRIMARY" && GameRules.IsTwoHanded(c.Item) && !open.Any(o => o.Token == "SECONDARY")) continue;
                        if (slot.Token == "SECONDARY" && (GameRules.IsTwoHanded(c.Item) ||
                            (IsWeapon(c.Item) && !dualWields) ||
                            picks.Any(p => p.Slot == "Primary" && GameRules.IsTwoHanded(p.Item)))) continue;
                        double score = GameRules.PetScore(c.Item, c.Tier, w, weaponSlot, haste);
                        if (score > bestScore) { bestScore = score; bestC = c; bestSlot = slot; }
                    }
                }
                if (bestC is null) break;

                bestC.Uses--;
                picks.Add(new PetPick(bestSlot.Slot, bestC.Item, bestC.Tier, bestScore));
                haste = Math.Max(haste, bestC.Item.Haste ?? 0);
                open.Remove(bestSlot);
                if (bestSlot.Token == "PRIMARY" && GameRules.IsTwoHanded(bestC.Item))
                    open.RemoveAll(o => o.Token == "SECONDARY");   // a two-hander takes both hands
            }

            // Show them in the normal slot order.
            var order = GameRules.EquipSlots.Select((s, i) => (s.Slot, i)).ToDictionary(x => x.Slot, x => x.i);
            return picks.OrderBy(p => order[p.Slot]).ToList();
        }
    }
}
