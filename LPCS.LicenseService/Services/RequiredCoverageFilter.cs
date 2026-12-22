using LPCS.LicenseService.Engine;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // REQUIRED COVERAGE FILTER
    //
    // Drops requirements that the user's current SKU set does NOT cover,
    // AND drops unknown component IDs not found in the catalog at all.
    //
    // Source: LicenseOptimizer.Core/Analytics/RequiredCoverageFilter.cs
    // ══════════════════════════════════════════════════════════════════════════════
    /*
    public static class RequiredCoverageFilter
    {
        /// <summary>
        /// Returns filtered required set: only components that
        ///   (a) exist in the catalog (known component IDs), AND
        ///   (b) are covered by the user's current SKUs.
        /// Unknown or uncovered components are moved to droppedRequired.
        /// </summary>
        public static HashSet<string> FilterByCurrentCoverage(
            HashSet<string> allCatalogComponentIds,   // every sku_id in license_component_map
            HashSet<string> currentCoverageComponents, // transitive coverage of user's current SKUs
            HashSet<string> required,
            out string[] droppedRequired)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var drop = new List<string>();

            foreach (var compId in required)
            {
                // (a) Unknown component — not in catalog at all (typo / stale data)
                if (!allCatalogComponentIds.Contains(compId))
                {
                    drop.Add(compId + " [unknown]");
                    continue;
                }

                // (b) Known but not in user's current coverage → drop
                if (currentCoverageComponents.Contains(compId))
                    keep.Add(compId);
                else
                    drop.Add(compId);
            }

            droppedRequired = drop.ToArray();
            return keep;
        }
    }
    */

    // ══════════════════════════════════════════════════════════════════════════════
    // REQUIRED COVERAGE FILTER
    //
    // Direct port of LicenseOptimizer.Core.Analytics.RequiredCoverageFilter.
    //
    // Purpose:
    //   After building requiredRaw, drop any component the user's current SKUs
    //   do not already cover. This prevents recommending a downgrade that adds
    //   a completely new product the tenant hasn't licensed.
    //
    //   Example: if user needs Teams but current coverage has no Teams at all,
    //   Teams is dropped from required (not the optimizer's job to add new products).
    // ══════════════════════════════════════════════════════════════════════════════

    public static class RequiredCoverageFilter
    {
        public static HashSet<string> FilterByCurrentCoverage(
            HashSet<string> allCatalogComponentIds,
            BitSet currentCoverage,
            PreparedCatalog prepared,
            HashSet<string> required,
            out string[] dropped)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var drop = new List<string>();

            foreach (var id in required)
            {
                // Unknown component (not in catalog at all) → drop
                if (!prepared.ComponentIndex.TryGetValue(id, out var idx))
                {
                    drop.Add(id);
                    continue;
                }

                // Only keep if the user's current coverage includes this capability
                if (currentCoverage.Test(idx))
                    keep.Add(id);
                else
                    drop.Add(id);
            }

            dropped = drop.ToArray();
            return keep;
        }
    }
}
