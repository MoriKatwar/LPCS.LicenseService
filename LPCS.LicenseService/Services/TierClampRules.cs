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
    public static class TierClampRules
    {
        /// <summary>
        /// For a ladder of component IDs (lowest tier first → highest tier last),
        /// if required set contains ANY tier from this ladder, replace it with
        /// the HIGHEST tier that is covered by the user's current SKUs.
        ///
        /// Example ladder: ["EXCHANGEDESKLESS", "EXCHANGESTANDARD", "EXCHANGEENTERPRISE"]
        /// If required contains EXCHANGESTANDARD but current coverage has EXCHANGEENTERPRISE,
        /// the required set is updated to EXCHANGEENTERPRISE (clamp up to current level).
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
}
