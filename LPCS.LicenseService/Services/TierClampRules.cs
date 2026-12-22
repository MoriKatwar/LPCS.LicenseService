using LPCS.LicenseService.Engine;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // TIER CLAMP RULES
    //
    // Prevents the optimizer from recommending a lower tier than what the user
    // currently has — even if usage data suggests a lower tier would suffice.
    //
    // Example: user has Exchange Plan 2 (100 GB mailbox). Usage data shows they
    // only actively use email (no large attachment habits). Without clamping,
    // engine might recommend Plan 1 (50 GB) — which could break the mailbox.
    // With clamping: if current coverage includes Plan 2, clamp to Plan 2.
    //
    // Applied to: Exchange, OneDrive, SharePoint (tiered ladder components).
    // Source: LicenseOptimizer.Core/Analytics/TierClampRules.cs
    // ══════════════════════════════════════════════════════════════════════════════
    /*
    public static class TierClampRules
    {
        /// <summary>
        /// For a ladder of component IDs (lowest tier first → highest tier last),
        /// if required set contains ANY tier from this ladder, replace it with
        /// the HIGHEST tier that is covered by the user's current SKUs.
        ///
        /// Example ladder: ["EXCHANGEDESKLESS", "ExOnline_Plan1", "ExOnline_Plan2"]
        /// If required contains ExOnline_Plan1 but current coverage has ExOnline_Plan2,
        /// the required set is updated to ExOnline_Plan2 (clamp up to current level).
        /// </summary>
        public static void ClampIfPresent(
            HashSet<string> required,
            HashSet<string> currentCoverageComponents,
            params string[] tierLadder)  // lowest → highest
        {
            // Only act if required set mentions any tier from this ladder
            if (!tierLadder.Any(required.Contains))
                return;

            // Find highest tier the user currently HAS
            int maxCurrentTier = -1;
            for (int i = tierLadder.Length - 1; i >= 0; i--)
            {
                if (currentCoverageComponents.Contains(tierLadder[i]))
                {
                    maxCurrentTier = i;
                    break;
                }
            }

            // Remove all ladder entries from required
            foreach (var t in tierLadder)
                required.Remove(t);

            // Re-add clamped tier (can't go below current)
            if (maxCurrentTier >= 0)
                required.Add(tierLadder[maxCurrentTier]);
            // If user has nothing from this ladder currently, leave requirement as-is
            // (the original required entry was already removed — don't add it back)
        }
    }
    */

    // ══════════════════════════════════════════════════════════════════════════════
    // TIER CLAMP RULES
    //
    // Direct port of LicenseOptimizer.Core.Analytics.TierClampRules
    // with PreparedCatalog from LPCS.LicenseService.Engine.
    //
    // Purpose:
    //   If a user currently has Plan2, they should not be recommended Plan1.
    //   ClampIfPresent replaces all tiers in a ladder with the highest tier the
    //   user's current coverage already includes.
    //
    // Usage in SeatDeltaCalculator:
    //   TierClampRules.ClampIfPresent(required, currentCoverage, prepared,
    //       "ExOnline_Kiosk", "ExOnline_Plan1", "ExOnline_Plan2");
    // ══════════════════════════════════════════════════════════════════════════════

    public static class TierClampRules
    {
        public static void ClampIfPresent(
            HashSet<string> required,
            BitSet currentCoverage,
            PreparedCatalog prepared,
            params string[] tierComponentIds)
        {
            if (!HasAny(required, tierComponentIds)) return;

            var maxTier = CurrentMaxTier(currentCoverage, prepared, tierComponentIds);

            foreach (var t in tierComponentIds)
                required.Remove(t);

            if (maxTier >= 0)
                required.Add(tierComponentIds[maxTier]);
        }

        private static bool HasAny(HashSet<string> set, string[] items)
        {
            foreach (var i in items)
                if (set.Contains(i)) return true;
            return false;
        }

        private static int CurrentMaxTier(BitSet covered, PreparedCatalog prepared,
            string[] tierComponentIds)
        {
            for (int i = tierComponentIds.Length - 1; i >= 0; i--)
            {
                if (prepared.ComponentIndex.TryGetValue(tierComponentIds[i], out var idx)
                    && covered.Test(idx))
                    return i;
            }
            return -1;
        }
    }
}
