using EQL.Models;

namespace EQL.Services
{
    /// Plans which exaltation to put in each Focus / Click / Worn / Proc slot of the character's gear.
    ///
    /// Rules (eqlwiki.com/Exaltations):
    ///  - Slots unlock with the receiving item's upgrade level: Focus +1, Click +2, Worn +3, Proc +4.
    ///  - An exaltation keeps its source item's class and slot limits: the receiving item must share a class
    ///    with it (one of the character's), and the receiving slot must be one the source item fits.
    ///  - Putting an exaltation in a slot replaces whatever effect of that kind the item had.
    /// Values: focus from FocusCatalog/FocusPreference, worn/click/proc from EffectCatalog and the stat weights.
    /// Only the best focus of each kind counts, and the same worn or click effect doesn't stack twice.
    public static class ExaltationPlanner
    {
        public record Candidate(string Kind, string Name, string Summary, double Value, string? Family, Item Source, bool Owned, int SourceTier);

        public record PlanRow(
            string Slot, Item Item, int ItemTier,
            string Kind, int RequiredTier, bool Locked,
            string? CurrentName, double CurrentValue,
            Candidate New, double Gain);

        public record Plan(List<PlanRow> Rows, double TotalGain, int EffectsKnown);

        private record Holder(string Slot, string Token, Item Item, int Tier);

        public static Plan Build(
            IEnumerable<GearOptimizer.SlotResult> results,
            bool ownedGear,                                 // true: plan the owned gear; false: the best-obtainable gear at max tier
            IEnumerable<Item> gearWithEffects,
            IReadOnlyDictionary<int, int> ownedTiers,       // ItemId -> highest tier owned
            IReadOnlyDictionary<int, int> ownedCounts,      // ItemId -> copies owned
            IReadOnlyCollection<string> classes,
            IReadOnlyDictionary<string, double> weights,
            FocusPreference? focus,
            EffectCatalog effects,
            bool ownedSourcesOnly)
        {
            var holders = results
                .Select(r => (r.Slot, Pick: ownedGear ? r.Owned : r.Best))
                .Where(x => x.Pick is not null)
                .Select(x => new Holder(x.Slot, GameRules.EquipSlots.First(s => s.Slot == x.Slot).Token, x.Pick!.Item,
                                        ownedGear ? x.Pick.Tier : GameRules.MaxTier))
                .ToList();
            // Copies already worn can't also give up their effect (in the owned plan); spare copies can.
            var wornCount = holders.GroupBy(h => h.Item.Id).ToDictionary(g => g.Key, g => g.Count());
            var spare = new Dictionary<int, int>();

            // ---- every usable exaltation, valued for this character ----
            var all = new List<Candidate>();
            foreach (var item in gearWithEffects)
            {
                if (!GameRules.CanUseAny(item.Class, classes) || GameRules.IsTemporary(item)) continue;
                bool owned = ownedTiers.TryGetValue(item.Id, out var ownedTier);
                if (!owned && !GameRules.IsAvailable(item)) continue;     // not in EQ Legends yet
                if (ownedSourcesOnly)
                {
                    if (!owned) continue;
                    int left = ownedCounts.GetValueOrDefault(item.Id, 1) - wornCount.GetValueOrDefault(item.Id);
                    if (left <= 0) continue;                         // every copy is being worn
                    spare[item.Id] = left;
                }

                foreach (var (kind, _, _) in ExaltationFinder.Kinds)
                    foreach (var c in CandidatesFrom(item, kind, owned, ownedTier, focus, weights, effects))
                        all.Add(c);
            }
            // Keep the best source per effect name and kind (owned sources preferred on ties).
            var byKind = all
                .GroupBy(c => (c.Kind, c.Name.ToUpperInvariant()))
                .Select(g => g.OrderByDescending(c => c.Owned).ThenByDescending(c => c.SourceTier).First())
                .GroupBy(c => c.Kind)
                .ToDictionary(g => g.Key, g => g.Where(c => c.Value > 0).OrderByDescending(c => c.Value).ToList());

            // ---- current state: each item's own effects ----
            var state = new Dictionary<(string Slot, string Kind), Candidate?>();
            foreach (var h in holders)
                foreach (var (kind, _, _) in ExaltationFinder.Kinds)
                    state[(h.Slot, kind)] = CandidatesFrom(h.Item, kind, true, h.Tier, focus, weights, effects)
                                            .OrderByDescending(c => c.Value).FirstOrDefault();
            var original = new Dictionary<(string, string), Candidate?>(state);
            var usedSources = new Dictionary<int, int>();   // source ItemId -> copies used

            // ---- greedy: keep making the single change that adds the most ----
            for (int round = 0; round < holders.Count * 4; round++)
            {
                (Holder H, string Kind, Candidate C, double Gain)? best = null;
                foreach (var h in holders)
                    foreach (var (kind, _, _) in ExaltationFinder.Kinds)
                    {
                        if (!byKind.TryGetValue(kind, out var list)) continue;
                        double before = KindTotal(state, kind);
                        int tried = 0;
                        foreach (var c in list)
                        {
                            if (tried >= 25) break;                       // the 25 strongest that fit are plenty
                            if (!Fits(h, c.Source, classes)) continue;
                            // Procs fire from weapon hits, so only put them on weapons.
                            if (kind == "proc" && !(h.Item.Dmg is > 0 && h.Item.Delay is > 0)) continue;
                            if (ownedSourcesOnly && usedSources.GetValueOrDefault(c.Source.Id) >= spare.GetValueOrDefault(c.Source.Id)) continue;
                            if (state[(h.Slot, kind)]?.Name == c.Name) continue;
                            tried++;
                            var keep = state[(h.Slot, kind)];
                            state[(h.Slot, kind)] = c;
                            double gain = KindTotal(state, kind) - before;
                            state[(h.Slot, kind)] = keep;
                            if (gain >= 2 && (best is null || gain > best.Value.Gain)) best = (h, kind, c, gain);
                        }
                    }
                if (best is null) break;
                var b = best.Value;
                state[(b.H.Slot, b.Kind)] = b.C;
                if (ownedSourcesOnly) usedSources[b.C.Source.Id] = usedSources.GetValueOrDefault(b.C.Source.Id) + 1;
            }

            // ---- report the changes ----
            var rows = new List<PlanRow>();
            foreach (var h in holders)
                foreach (var (kind, _, tier) in ExaltationFinder.Kinds)
                {
                    var now = state[(h.Slot, kind)];
                    var was = original[(h.Slot, kind)];
                    if (now is null || ReferenceEquals(now, was)) continue;
                    rows.Add(new PlanRow(h.Slot, h.Item, h.Tier, kind, tier, h.Tier < tier,
                        was?.Name, was?.Value ?? 0, now, 0));
                }
            // Gain per row: re-add the changes one at a time in order of value.
            var replay = new Dictionary<(string, string), Candidate?>(original);
            foreach (var r in rows.OrderByDescending(r => r.New.Value).ToList())
            {
                double before = KindTotal(replay, r.Kind);
                replay[(r.Slot, r.Kind)] = r.New;
                int i = rows.IndexOf(r);
                rows[i] = r with { Gain = KindTotal(replay, r.Kind) - before };
            }

            var order = GameRules.EquipSlots.Select((s, i) => (s.Slot, i)).ToDictionary(x => x.Slot, x => x.i);
            var kindOrder = ExaltationFinder.Kinds.Select((k, i) => (k.Kind, i)).ToDictionary(x => x.Kind, x => x.i);
            rows = rows.OrderBy(r => order[r.Slot]).ThenBy(r => kindOrder[r.Kind]).ToList();
            return new Plan(rows, rows.Sum(r => r.Gain), effects.Count);
        }

        /// Total value of one kind across all gear, counting each focus family once (best wins)
        /// and each named worn/click effect once (Aura of Battle stacks when worn, per the wiki).
        private static double KindTotal(Dictionary<(string Slot, string Kind), Candidate?> state, string kind)
        {
            var list = state.Where(kv => kv.Key.Kind == kind && kv.Value is not null).Select(kv => kv.Value!).ToList();
            return kind switch
            {
                "focus" => list.GroupBy(c => c.Family ?? c.Name).Sum(g => g.Max(c => c.Value)),
                "worn" => list.GroupBy(c => c.Name.Equals("Aura of Battle", StringComparison.OrdinalIgnoreCase) ? Guid.NewGuid().ToString() : c.Name.ToUpperInvariant())
                              .Sum(g => g.Max(c => c.Value)),
                "click" => list.GroupBy(c => c.Name.ToUpperInvariant()).Sum(g => g.Max(c => c.Value)),
                _ => list.Sum(c => c.Value),     // procs on different items all fire
            };
        }

        /// Can an exaltation from `source` go into the item in holder `h`?
        private static bool Fits(Holder h, Item source, IReadOnlyCollection<string> classes)
        {
            if (source.Id == h.Item.Id) return false;
            // One of the character's classes must be able to use both items.
            if (!classes.Any(c => GameRules.CanUse(h.Item.Class, c) && GameRules.CanUse(source.Class, c))) return false;
            // The receiving slot must be one the source item fits (the Any slots take anything).
            if (h.Token == GameRules.AnyToken) return true;
            return GameRules.SlotTokens(source.Slot).Contains(h.Token);
        }

        private static IEnumerable<Candidate> CandidatesFrom(Item item, string kind, bool owned, int ownedTier,
            FocusPreference? focus, IReadOnlyDictionary<string, double> weights, EffectCatalog effects)
        {
            foreach (var effect in ExaltationFinder.EffectsOfKind(item, kind))
            {
                var (name, _) = ExaltationFinder.SplitEffect(effect);
                if (name.Length == 0) continue;
                if (kind == "focus")
                {
                    var info = FocusCatalog.Lookup(name);
                    if (info is null || focus is null) continue;
                    yield return new Candidate(kind, name, info.Family.Affects, focus.ValueOf(info), info.Family.Key, item, owned, ownedTier);
                }
                else
                {
                    var info = effects.Get(name);
                    if (info is null) continue;
                    yield return new Candidate(kind, name, EffectCatalog.Summary(info), EffectCatalog.Value(info, kind, weights), null, item, owned, ownedTier);
                }
            }
        }
    }
}
