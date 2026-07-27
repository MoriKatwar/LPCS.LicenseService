using LPCS.LicenseService.Domain;
using System.Text.Json;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // CATALOG RESOLVER
    //
    // Resolves the transitive include tree from LicenseComponentMap at runtime.
    //
    // The license_component_map table stores only DIRECT children in includes_json
    // (one level, mirroring catalog.yaml). The optimizer needs to know whether a
    // given top-level SKU (e.g. M365_E3) transitively includes a capability
    // (e.g. ExOnline_Plan2).
    //
    // CatalogResolver builds an in-memory dictionary from the full catalog and
    // exposes:
    //   GetAllIncludes(skuId)        — full transitive set of included sku_ids
    //   Satisfies(skuId, features)   — true if the SKU covers all required features
    //
    // Instantiate once per optimization run — pass the pre-loaded catalog list.
    // ══════════════════════════════════════════════════════════════════════════════

    public class CatalogResolver
    {
        private readonly Dictionary<string, LicenseComponentMap> _byId;
        // Cache: skuId → full transitive include set
        private readonly Dictionary<string, HashSet<string>> _includeCache = new();

        public CatalogResolver(IEnumerable<LicenseComponentMap> catalog)
        {
            _byId = catalog.ToDictionary(s => s.SkuId);
        }

        // ── Get all transitive includes (recursive, cycle-safe) ──────────────────
        public HashSet<string> GetAllIncludes(string skuId)
        {
            if (_includeCache.TryGetValue(skuId, out var cached))
                return cached;

            var result = new HashSet<string>();
            Expand(skuId, result, new HashSet<string>());
            _includeCache[skuId] = result;
            return result;
        }

        private void Expand(string skuId, HashSet<string> result, HashSet<string> visited)
        {
            if (!visited.Add(skuId)) return;   // cycle guard

            if (!_byId.TryGetValue(skuId, out var sku)) return;

            var directIncludes = ParseJsonArray(sku.IncludesJson);
            foreach (var child in directIncludes)
            {
                result.Add(child);
                Expand(child, result, visited);
            }
        }

        // ── Check if a SKU satisfies a user's feature requirements ───────────────
        public bool Satisfies(string skuId, UserFeatureRequirement req)
        {
            if (!_byId.TryGetValue(skuId, out var sku)) return false;
            if (!sku.Purchasable) return false;

            var all = GetAllIncludes(skuId);
            all.Add(skuId);   // the SKU itself counts as an include

            // Email tier
            if (req.NeedsEmailPlan2 && !Includes(all, "EXCHANGEENTERPRISE")) return false;
            if (req.NeedsEmailPlan1 && !Includes(all, "EXCHANGESTANDARD", "EXCHANGEENTERPRISE")) return false;
            if (req.NeedsEmailKiosk && !Includes(all, "EXCHANGEDESKLESS", "EXCHANGESTANDARD", "EXCHANGEENTERPRISE")) return false;

            // Collaboration
            if (req.NeedsTeams && !Includes(all, "Microsoft_Teams_EEA_New", "Teams_Ess")) return false;
            //if (req.NeedsSharePoint && !Includes(all, "SHAREPOINTSTANDARD", "SHAREPOINTENTERPRISE", "NonPurch_SharepointKiosk")) return false;
            if (req.NeedsSharePoint && !Includes(all, "SHAREPOINTSTANDARD", "SHAREPOINTENTERPRISE")) return false;
            //if (req.NeedsOneDrive && !Includes(all, "WACONEDRIVESTANDARD", "WACONEDRIVEENTERPRISE", "NonPurch_OneDriveKiosk")) return false;
            if (req.NeedsOneDrive && !Includes(all, "WACONEDRIVESTANDARD", "WACONEDRIVEENTERPRISE")) return false;

            // Desktop Office Apps
            if (req.NeedsOfficeApps && !Includes(all, "OFFICESUBSCRIPTION", "O365_BUSINESS")) return false;

            // Advanced
            if (req.NeedsAdvancedCompliance && !Includes(all, "EXCHANGEARCHIVE_ADDON", "EXCHANGEENTERPRISE")) return false;
            if (req.NeedsAdvancedSecurity && !Includes(all, "DEFENDER_ENDPOINT_P1", "Def_EP_Plan2", "Def_Suite")) return false;
            if (req.NeedsAdvancedAnalytics && !Includes(all, "POWER_BI_PRO", "PBI_PREMIUM_PER_USER")) return false;

            return true;
        }

        // ── True if the include set contains ANY of the given component ids ───────
        private static bool Includes(HashSet<string> all, params string[] anyOf)
            => anyOf.Any(all.Contains);

        // ── Check if a prerequisite rule is satisfied by the user's current SKUs ─
        public bool PrerequisiteMet(string skuId, IEnumerable<string> userCurrentSkuIds)
        {
            if (!_byId.TryGetValue(skuId, out var sku)) return true;
            if (string.IsNullOrWhiteSpace(sku.RequiresJson)) return true;

            try
            {
                // requires_json: { "anyOf": [["SPE_E3"], ["ENTERPRISEPACK", "EMS"]] }
                var doc = JsonDocument.Parse(sku.RequiresJson);
                var anyOf = doc.RootElement.GetProperty("anyOf");
                var userSet = userCurrentSkuIds.ToHashSet();

                foreach (var group in anyOf.EnumerateArray())
                {
                    var required = group.EnumerateArray().Select(e => e.GetString()!).ToList();
                    if (required.All(userSet.Contains))
                        return true;   // all items in this group are present
                }
                return false;  // no group fully satisfied
            }
            catch
            {
                return true;   // malformed JSON — don't block the recommendation
            }
        }

        public LicenseComponentMap? GetSku(string skuId)
            => _byId.TryGetValue(skuId, out var s) ? s : null;

        public IEnumerable<LicenseComponentMap> AllPurchasable()
            => _byId.Values.Where(s => s.Purchasable && s.IsActive);

        private static List<string> ParseJsonArray(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
            catch { return new(); }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // FindCheapest — greedy set-cover solver
        //
        // Finds the globally cheapest combination of purchasable SKUs that covers
        // all required component IDs. Supports multi-SKU recommendations
        // (e.g. Business_Basic + Def_EP_Plan1).
        //
        // Algorithm: greedy warm-start → branch-and-bound pruning
        // Source: LicenseOptimizer.Core/Engine/LicenseOptimizer.cs
        // ══════════════════════════════════════════════════════════════════════════
        public FindCheapestResult FindCheapest(
            HashSet<string> requiredComponents,
            Dictionary<string, decimal> priceMap,
            bool allowFrontline = true,
            string? minimumTierFloor = null,
            string segment = "Commercial",
            bool allowBusiness = true)
        {
            if (requiredComponents.Count == 0)
                return new FindCheapestResult(0m, new List<LicenseComponentMap>());

            // All component IDs → index for bit-position
            var allComponentIds = _byId.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            int bitCount = allComponentIds.Count;
            var componentIndex = allComponentIds
                .Select((id, i) => (id, i))
                .ToDictionary(x => x.id, x => x.i, StringComparer.OrdinalIgnoreCase);

            // Build needed bitset
            var needed = new bool[bitCount];
            foreach (var comp in requiredComponents)
                if (componentIndex.TryGetValue(comp, out var idx))
                    needed[idx] = true;

            // Build candidate list
            // Catalog tier values: Frontline | BusinessBasic | BusinessStandard | BusinessPremium | E1 | E3 | E5 | Component
            // Note: ALL frontline SKUs (M365_F1, M365_F3, O365_F3) share tier="Frontline"
            var tierOrder = new[] { "None","Frontline","F1","F3","BusinessBasic","BusinessStandard",
                                "BusinessPremium","E1","E3","E5","Component" };

            var candidates = _byId.Values
                .Where(s => s.Purchasable && s.IsActive)
                .Where(s => allowFrontline || (s.UserType != "F"))
                .Where(s => allowBusiness || (!IsBusinessSku(s)))
                .Where(s => minimumTierFloor == null ||
                            Array.IndexOf(tierOrder, s.Tier) >= Array.IndexOf(tierOrder, minimumTierFloor))
                .Where(s => priceMap.ContainsKey(s.SkuId))
                .Select(s =>
                {
                    var coverage = new bool[bitCount];
                    var includes = GetAllIncludes(s.SkuId);
                    includes.Add(s.SkuId);
                    foreach (var inc in includes)
                        if (componentIndex.TryGetValue(inc, out var i))
                            coverage[i] = true;
                    return new { Sku = s, Price = priceMap[s.SkuId], Coverage = coverage };
                })
                .Where(c => Intersects(c.Coverage, needed))    // must cover at least one required bit
                .OrderByDescending(c => Score(c.Coverage, needed, c.Price))
                .ToList();

            if (candidates.Count == 0)
                return new FindCheapestResult(decimal.MaxValue, new List<LicenseComponentMap>());

            // Greedy warm start
            decimal bestPrice = decimal.MaxValue;
            List<LicenseComponentMap> bestSet = new();

            var remaining = (bool[])needed.Clone();
            var greedySet = new List<LicenseComponentMap>();
            decimal greedyPrice = 0m;

            foreach (var c in candidates)
            {
                if (!Intersects(c.Coverage, remaining)) continue;
                greedySet.Add(c.Sku);
                greedyPrice += c.Price;
                for (int i = 0; i < bitCount; i++)
                    if (c.Coverage[i]) remaining[i] = false;
                if (IsZero(remaining)) break;
            }

            if (IsZero(remaining))
            {
                bestPrice = greedyPrice;
                bestSet = new List<LicenseComponentMap>(greedySet);
            }

            // Branch and bound
            var chosen = new List<LicenseComponentMap>();
            var covered = new bool[bitCount];
            Search(0, 0m, covered);

            return new FindCheapestResult(bestPrice, bestSet);

            void Search(int startIdx, decimal currentPrice, bool[] currentCovered)
            {
                if (currentPrice >= bestPrice) return;

                if (Covers(currentCovered, needed))
                {
                    // Verify requires_json prerequisites are satisfied
                    // e.g. Def_Suite requires M365_E3 or (O365_E3 + EMS_E3)
                    if (!AllRequirementsSatisfied(chosen))
                        return;

                    bestPrice = currentPrice;
                    bestSet = new List<LicenseComponentMap>(chosen);
                    return;
                }

                for (int i = startIdx; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    var remaining2 = AndNot(needed, currentCovered);
                    if (!Intersects(c.Coverage, remaining2)) continue;

                    chosen.Add(c.Sku);
                    var next = Or(currentCovered, c.Coverage);
                    Search(i + 1, currentPrice + c.Price, next);
                    chosen.RemoveAt(chosen.Count - 1);
                }
            }
        }

        private static bool IsBusinessSku(LicenseComponentMap s)
            => string.Equals(s.SkuType, "Business", StringComparison.OrdinalIgnoreCase)
               || s.SkuId.StartsWith("Business_", StringComparison.OrdinalIgnoreCase);

        private static bool AllRequirementsSatisfied(List<LicenseComponentMap> chosen)
        {
            if (chosen.Count == 0) return true;
            var chosenIds = new HashSet<string>(chosen.Select(x => x.SkuId),
                            StringComparer.OrdinalIgnoreCase);
            foreach (var sku in chosen)
            {
                if (string.IsNullOrWhiteSpace(sku.RequiresJson)) continue;
                try
                {
                    var doc = System.Text.Json.JsonDocument.Parse(sku.RequiresJson);
                    var anyOf = doc.RootElement.GetProperty("anyOf");
                    var satisfied = false;
                    foreach (var group in anyOf.EnumerateArray())
                    {
                        var needed2 = group.EnumerateArray()
                                           .Select(e => e.GetString()!)
                                           .ToList();
                        if (needed2.All(chosenIds.Contains)) { satisfied = true; break; }
                    }
                    if (!satisfied) return false;
                }
                catch { /* malformed JSON — don't block */ }
            }
            return true;
        }

        private static double Score(bool[] coverage, bool[] needed, decimal price)
        {
            int hits = 0;
            for (int i = 0; i < coverage.Length; i++)
                if (coverage[i] && needed[i]) hits++;
            return price > 0 ? hits / (double)price : 0;
        }

        private static bool Intersects(bool[] a, bool[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (a[i] && b[i]) return true;
            return false;
        }

        private static bool Covers(bool[] covered, bool[] needed)
        {
            for (int i = 0; i < needed.Length; i++)
                if (needed[i] && !covered[i]) return false;
            return true;
        }

        private static bool IsZero(bool[] a)
        {
            foreach (var b in a) if (b) return false;
            return true;
        }

        private static bool[] Or(bool[] a, bool[] b)
        {
            var r = (bool[])a.Clone();
            for (int i = 0; i < b.Length; i++) if (b[i]) r[i] = true;
            return r;
        }

        private static bool[] AndNot(bool[] a, bool[] b)
        {
            var r = (bool[])a.Clone();
            for (int i = 0; i < b.Length; i++) if (b[i]) r[i] = false;
            return r;
        }
    }

    public record FindCheapestResult(decimal TotalPrice, List<LicenseComponentMap> SelectedSkus);
}
