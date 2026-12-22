using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using System.Linq;
using System.Text.Json;

namespace LPCS.LicenseService.Engine
{
    // ══════════════════════════════════════════════════════════════════════════════
    // LICENSE OPTIMIZER — FindCheapest solver
    //
    // Direct port of LicenseOptimizer.Core.Engine.LicenseOptimizer with
    // SkuDef replaced by LicenseComponentMap and Segment replaced by string.
    //
    // Algorithm (unchanged from core):
    //   1. Build candidate list: purchasable, price available, covers ≥1 needed bit
    //   2. Greedy warm-start: pick highest coverage/price-ratio first → upper bound
    //   3. Branch-and-bound: prune branches that already exceed best found price
    //   4. Post-filter: drop any result where Requires.AnyOf is not satisfied
    // ══════════════════════════════════════════════════════════════════════════════

    public static class LicenseOptimizer
    {
        public static OptimizationResult FindCheapest(
            List<LicenseComponentMap> allSkus,
            PreparedCatalog prepared,
            OptimizationRequest request,
            Func<LicenseComponentMap, bool>? skuFilter = null)
        {
            if (allSkus is null) throw new ArgumentNullException(nameof(allSkus));
            if (prepared is null) throw new ArgumentNullException(nameof(prepared));
            if (request is null) throw new ArgumentNullException(nameof(request));

            skuFilter ??= (_ => true);

            // Build needed bitset from required component IDs
            var needed = BitSet.Create(prepared.ComponentIndex.Count);
            foreach (var comp in request.RequiredComponents)
            {
                if (!prepared.ComponentIndex.TryGetValue(comp, out var idx))
                    throw new InvalidOperationException(
                        $"Required component '{comp}' not found in catalog. " +
                        "Ensure license_component_map contains this SkuId.");
                needed.Set(idx);
            }

            // Build candidate list — price comes from the RESOLVED priceMap
            // (Tenant/Reseller/SuperAdmin overrides → price list → ERP fallback),
            // never from CatalogEngine.GetPrice (raw catalog ERP price, blind to
            // any override). This is the fix: previously every pricing override
            // had zero effect on which combination the solver picked, because
            // Candidate.Price was sourced from the catalog directly.
            var candidates = allSkus
                .Where(s => s.Purchasable)
                .Where(skuFilter)
                .Where(s => CatalogEngine.IsAllowedForUserType(s, request.UserType))
                .Where(s => request.PriceMap.ContainsKey(s.SkuId))
                .Select(s => new Candidate
                {
                    Sku = s,
                    Price = request.PriceMap[s.SkuId],
                    Coverage = prepared.CoverageBits[s.SkuId],
                })
                .Where(c => c.Coverage.Intersects(needed))
                .ToList();

            // Greedy warm-start for initial upper bound
            var greedy = GreedyCover(candidates, needed);

            decimal bestPrice;
            List<LicenseComponentMap> bestSet;

            if (AllRequirementsSatisfied(greedy.selected))
            {
                bestPrice = greedy.totalPrice;
                bestSet = greedy.selected;
            }
            else
            {
                bestPrice = decimal.MaxValue;
                bestSet = new List<LicenseComponentMap>();
            }

            // Sort candidates for branch pruning:
            //   1. Component type first (standalone components before bundles/suites)
            //   2. Then by Score descending (most useful coverage per EUR)
            //   3. Then by price ascending (cheaper first within same score)
            //
            // This ordering ensures the greedy warm-start and the branch-and-bound
            // explore standalone components before resorting to bundles, so that
            // a user needing only Intune_Plan1 gets the standalone product (~82€)
            // rather than EMS_E3 (~190€) that bundles Intune with extras they
            // don't need.
            candidates = candidates
                .OrderBy(c => SkuTypeSortOrder(c.Sku.SkuType))
                .ThenByDescending(c => Score(c, needed))
                .ThenBy(c => c.Price)
                .ToList();

            var chosen = new List<LicenseComponentMap>();
            var covered = BitSet.Create(prepared.ComponentIndex.Count);

            Search(0, 0m, covered);

            return new OptimizationResult
            {
                TotalPrice = bestPrice,
                SelectedSkus = bestSet,
                Covered = BuildCovered(prepared, bestSet),
                Needed = needed,
            };

            // ── Branch-and-bound ─────────────────────────────────────────────────
            void Search(int startIdx, decimal currentPrice, BitSet currentCovered)
            {
                // Prune: already more expensive than best
                if (currentPrice >= bestPrice) return;

                // All required bits covered — check Requires.AnyOf constraints
                if (currentCovered.Covers(needed))
                {
                    if (!AllRequirementsSatisfied(chosen)) return;

                    bestPrice = currentPrice;
                    bestSet = new List<LicenseComponentMap>(chosen);
                    return;
                }

                for (int i = startIdx; i < candidates.Count; i++)
                {
                    var c = candidates[i];

                    if (!AddsNewCoverage(currentCovered, c.Coverage, needed)) continue;

                    chosen.Add(c.Sku);
                    var nextCovered = currentCovered.Clone();
                    nextCovered.OrWith(c.Coverage);

                    Search(i + 1, currentPrice + c.Price, nextCovered);

                    chosen.RemoveAt(chosen.Count - 1);
                }
            }
        }

        // ── Requires.AnyOf post-validation ───────────────────────────────────────
        // Mirrors AllRequirementsSatisfied from LicenseOptimizer.Core exactly.
        // A SKU's Requires rule is satisfied when ALL IDs in at least one group
        // are present in the chosen set.

        public static bool RequirementsSatisfied(IEnumerable<LicenseComponentMap> selectedSkus)
            => AllRequirementsSatisfied(selectedSkus.ToList());

        private static readonly JsonSerializerOptions _jsonOpts = new()
        {
            PropertyNameCaseInsensitive = true
        };
        private static List<string> ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, _jsonOpts)
                       ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }
        private static bool AllRequirementsSatisfied(List<LicenseComponentMap> chosen)
        {
            var chosenIds = new HashSet<string>(
                chosen.Select(x => x.SkuId),
                StringComparer.OrdinalIgnoreCase);

            foreach (var sku in chosen)
            {
                var rule = ParseJson(sku.RequiresJson);
                if (rule is null || rule.Count == 0) continue;

                var satisfied = rule.Any(group =>
                    group.All(reqId => chosenIds.Contains(reqId.ToString())));

                if (!satisfied) return false;
            }
            return true;
        }

        // ── Greedy warm-start ─────────────────────────────────────────────────────

        private static (decimal totalPrice, List<LicenseComponentMap> selected)
            GreedyCover(List<Candidate> candidates, BitSet needed)
        {
            var remaining = needed.Clone();
            var selected = new List<LicenseComponentMap>();
            decimal total = 0m;

            while (!remaining.IsZero())
            {
                Candidate? best = null;
                double bestScore = 0;

                foreach (var c in candidates)
                {
                    if (!c.Coverage.Intersects(remaining)) continue;
                    // Use the same waste-penalised Score so the greedy warm-start
                    // also prefers standalone components over bundles.
                    var score = Score(c, remaining);
                    if (score > bestScore) { bestScore = score; best = c; }
                }

                if (best is null) break;

                selected.Add(best.Sku);
                total += best.Price;
                remaining.AndNotWith(best.Coverage);
            }

            return remaining.IsZero()
                ? (total, selected)
                : (decimal.MaxValue, new List<LicenseComponentMap>());
        }


        // ── Helpers ───────────────────────────────────────────────────────────────

        // Returns sort order by SKU type: standalone components sort first,
        // bundles second, suites last. Within each tier the Score/price ordering
        // handles the final ranking. This implements "prefer the most granular
        // product that satisfies the requirement before escalating to bundles."
        private static int SkuTypeSortOrder(string? skuType) => skuType switch
        {
            "Component" => 0,
            "Bundle" => 1,
            "Business" => 2,
            "Suite" => 3,
            _ => 4,
        };

        private static bool AddsNewCoverage(BitSet covered, BitSet candidateCoverage, BitSet needed)
        {
            var remaining = needed.Clone();
            remaining.AndNotWith(covered);
            return candidateCoverage.Intersects(remaining);
        }

        // Score: higher = better candidate to satisfy remaining needed bits.
        //
        // PRIMARY:  useful bits covered per EUR — maximise coverage efficiency.
        // PENALTY:  waste bits (covered beyond what's needed) — prefer granular
        //           standalone components over large bundles that over-cover.
        //           A Component covering exactly 1 needed bit beats a Bundle
        //           covering that same bit plus 5 others at a higher price.
        //
        // Result: solver naturally tries standalone components first, then
        //         bundles only when they offer better overall cost coverage.
        private static double Score(Candidate c, BitSet needed)
        {
            if (!c.Coverage.Intersects(needed)) return 0.0;

            var usefulBits = c.Coverage.CountIntersect(needed);   // bits that satisfy a need
            var totalBits = c.Coverage.PopCount();               // all bits covered by this SKU
            var wasteBits = totalBits - usefulBits;              // extra bits (over-coverage)

            // Efficiency: useful coverage per EUR
            var efficiency = (double)usefulBits / (double)c.Price;

            // Waste penalty: small deduction per unnecessary bit so that a
            // Component covering exactly the needed bits ranks above a Bundle
            // covering those same bits plus many more at a proportionally higher price.
            const double wastePenalty = 0.0001;
            return efficiency - (wasteBits * wastePenalty);
        }

        private static BitSet BuildCovered(PreparedCatalog prepared, List<LicenseComponentMap> selected)
        {
            var covered = BitSet.Create(prepared.ComponentIndex.Count);
            foreach (var sku in selected)
                if (prepared.CoverageBits.TryGetValue(sku.SkuId, out var bits))
                    covered.OrWith(bits);
            return covered;
        }

        private sealed class Candidate
        {
            public required LicenseComponentMap Sku { get; init; }
            public required decimal Price { get; init; }
            public required BitSet Coverage { get; init; }
        }
    }
}
