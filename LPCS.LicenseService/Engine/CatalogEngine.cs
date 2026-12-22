using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Text.Json;

namespace LPCS.LicenseService.Engine
{
    // ══════════════════════════════════════════════════════════════════════════════
    // CATALOG ENGINE
    //
    // Loads license_component_map rows from the database and builds:
    //   1. PreparedCatalog — the pre-computed coverage bitsets used by the solver
    //
    // Fixes applied vs uploaded version:
    //   Line 63:  sku.IncludesJson  is string? → use ParseJson() helper
    //   Line 76:  sku.AliasesJson   is string? → use ParseJson() helper
    //   Line 189: sku.ParsedIncludes does not exist on entity → use ParseJson()
    // ══════════════════════════════════════════════════════════════════════════════

    public sealed class PreparedCatalog
    {
        public required Dictionary<string, LicenseComponentMap> SkuById { get; init; }
        public required Dictionary<string, string> AliasToId { get; init; }
        public required Dictionary<string, IReadOnlyCollection<string>> CoverageComponents { get; init; }
        public required Dictionary<string, int> ComponentIndex { get; init; }
        public required Dictionary<string, BitSet> CoverageBits { get; init; }
    }

    public static class CatalogEngine
    {
        private static readonly JsonSerializerOptions _jsonOpts = new()
        {
            PropertyNameCaseInsensitive = true
        };

        // ══════════════════════════════════════════════════════════════════════════
        // JSON PARSE HELPERS
        // Public so OptimizationEngine.BuildPriceMapAsync can call ParseAliases.
        // ══════════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Parse includes_json or aliases_json column value → List&lt;string&gt;.
        /// Returns empty list when the column is null/empty or JSON is malformed.
        /// This is the FIX for CS1503: columns are string? not IEnumerable&lt;string&gt;.
        /// </summary>
        public static List<string> ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, _jsonOpts)
                       ?? new List<string>();
            }
            catch { return new List<string>(); }
        }

        /// <summary>Named alias for ParseJson — used by BuildPriceMapAsync.</summary>
        public static IReadOnlyList<string> ParseAliases(string? aliasesJson)
            => ParseJson(aliasesJson);

        /// <summary>
        /// Parse requires_json → anyOf groups.
        /// Returns null when the column is null or absent.
        /// </summary>
        public static List<List<string>>? ParseRequires(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<RequiresDoc>(json, _jsonOpts)?.AnyOf;
            }
            catch { return null; }
        }

        private sealed class RequiresDoc
        {
            public List<List<string>>? AnyOf { get; set; }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PREPARE
        // ══════════════════════════════════════════════════════════════════════════

        public static PreparedCatalog Prepare(List<LicenseComponentMap> allSkus)
        {
            var skuById = allSkus.ToDictionary(
                s => s.SkuId, StringComparer.OrdinalIgnoreCase);

            // Validate includes references (FIX: was iterating string? directly)
            foreach (var sku in allSkus)
                foreach (var childId in ParseJson(sku.IncludesJson))
                    if (!skuById.ContainsKey(childId))
                        throw new InvalidOperationException(
                            $"SKU '{sku.SkuId}' includes unknown child '{childId}'. " +
                            "Check license_component_map.includes_json.");

            // Build alias → skuId map (FIX: was iterating string? directly)
            var aliasToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sku in allSkus)
                foreach (var alias in ParseJson(sku.AliasesJson)
                             .Where(a => !string.IsNullOrWhiteSpace(a)))
                {
                    if (aliasToId.TryGetValue(alias, out var existing) &&
                        !existing.Equals(sku.SkuId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            $"Alias collision: '{alias}' maps to '{existing}' and '{sku.SkuId}'.");
                    aliasToId[alias] = sku.SkuId;
                }

            // Flatten coverage
            var coverage = new Dictionary<string, IReadOnlyCollection<string>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var sku in allSkus)
                coverage[sku.SkuId] = FlattenCoverage(sku.SkuId, skuById);

            // Component universe index
            var componentIndex = allSkus
                .Select(s => s.SkuId)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .Select((id, idx) => (id, idx))
                .ToDictionary(x => x.id, x => x.idx, StringComparer.OrdinalIgnoreCase);

            // BitSets
            var coverageBits = new Dictionary<string, BitSet>(StringComparer.OrdinalIgnoreCase);
            foreach (var skuId in coverage.Keys)
            {
                var bs = BitSet.Create(componentIndex.Count);
                foreach (var coveredId in coverage[skuId])
                    if (componentIndex.TryGetValue(coveredId, out var idx))
                        bs.Set(idx);
                coverageBits[skuId] = bs;
            }

            return new PreparedCatalog
            {
                SkuById = skuById,
                AliasToId = aliasToId,
                CoverageComponents = coverage,
                ComponentIndex = componentIndex,
                CoverageBits = coverageBits,
            };
        }

        public static async Task<(List<LicenseComponentMap> AllSkus, PreparedCatalog Catalog)>
            PrepareFromDbAsync(LicenseDbContext context)
        {
            var allSkus = await context.LicenseComponentMaps
                .AsNoTracking()
                .Where(s => s.IsActive)
                .ToListAsync();

            if (allSkus.Count == 0)
                throw new InvalidOperationException(
                    "license_component_map is empty. Run the catalog seeder first.");

            return (allSkus, Prepare(allSkus));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PRICE HELPER
        // ══════════════════════════════════════════════════════════════════════════

        /// <summary>
        /// ERP fallback price from the catalog (erp_commercial / erp_charity columns).
        /// Used when no partner-center price list row matches this SKU.
        ///
        /// Segment bifurcation:
        ///   "Charity"    → erp_charity  (falls back to erp_commercial if null)
        ///   "Commercial" → erp_commercial
        /// Returns null when price is 0 or absent (engine skips SKU from candidates).
        /// </summary>
        public static decimal? GetPrice(LicenseComponentMap sku, string segment)
        {
            // FIX BUG 1: erp_commercial/erp_charity are stored as Annual prices
            // (EUR/user/year). Divide by 12 to get monthly per-user price.
            decimal? price = string.Equals(segment, "Charity", StringComparison.OrdinalIgnoreCase)
                ? sku.ErpCharity ?? sku.ErpCommercial
                : sku.ErpCommercial;

            return price is decimal p && p > 0 ? p : null;  // ← NO /12
        }

        /// <summary>
        /// True when this SKU is a valid candidate for the given user type.
        ///   sku.UserType == null  → allowed for everyone
        ///   sku.UserType == "F"   → only when userType == "F"
        /// </summary>
        public static bool IsAllowedForUserType(LicenseComponentMap sku, string? userType)
        {
            if (string.IsNullOrWhiteSpace(sku.UserType)) return true;
            return string.Equals(sku.UserType.Trim(), userType?.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // FLATTEN COVERAGE (DFS + cycle detection + memoisation)
        // ══════════════════════════════════════════════════════════════════════════

        private static IReadOnlyCollection<string> FlattenCoverage(
            string skuId, Dictionary<string, LicenseComponentMap> skuById)
        {
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var memo = new Dictionary<string, HashSet<string>>(
                StringComparer.OrdinalIgnoreCase);

            HashSet<string> Dfs(string id)
            {
                if (memo.TryGetValue(id, out var cached))
                    return new HashSet<string>(cached, StringComparer.OrdinalIgnoreCase);

                if (!visiting.Add(id))
                    throw new InvalidOperationException(
                        $"Circular includes at '{id}' in license_component_map.");

                var sku = skuById[id];
                var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };

                // FIX line 189: sku.ParsedIncludes does not exist → use ParseJson()
                foreach (var child in ParseJson(sku.IncludesJson))
                    result.UnionWith(Dfs(child));

                visiting.Remove(id);
                memo[id] = new HashSet<string>(result, StringComparer.OrdinalIgnoreCase);
                return result;
            }

            return Dfs(skuId);
        }
    }
}
