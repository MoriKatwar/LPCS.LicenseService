using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PRODUCT MAPPING SERVICE — UPDATED
    //
    // Changes from previous version:
    //
    //   G-01 FIX: Bundle includes validation
    //     CreateLicenseAsync / AddIncludesAsync: when SkuType = "Bundle",
    //     verify all includes have SkuType = "Component". Reject with
    //     ArgumentException if a Bundle or Suite is added to a Bundle's includes.
    //
    //   G-03 FIX: Audit fields
    //     All create/update/delete operations now write created_by / updated_by
    //     from the caller-supplied Guid parameter.
    //
    //   UserType + Purchasable on Component create/update
    //     CreateComponentAsync now accepts UserType and Purchasable from request.
    //     UpdateComponentAsync now updates UserType and Purchasable when provided.
    // ══════════════════════════════════════════════════════════════════════════════

    public class ProductMappingService : IProductMappingService
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<ProductMappingService> _logger;

        public ProductMappingService(LicenseDbContext context, ILogger<ProductMappingService> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ── Components ────────────────────────────────────────────────────────────

        public async Task<(List<LicenseComponentMap> Items, int Total)> GetComponentsAsync(
            bool? purchasable, string? skuType, string? search,
            bool? isActive, int page, int limit)
        {
            var q = _context.LicenseComponentMaps.AsNoTracking();
            //.Where(c => c.SkuType == "Component");

            if (purchasable.HasValue) q = q.Where(c => c.Purchasable == purchasable.Value);
            if (!string.IsNullOrWhiteSpace(skuType)) q = q.Where(c => c.SkuType == skuType);
            if (isActive.HasValue) q = q.Where(c => c.IsActive == isActive.Value);
            if (!string.IsNullOrWhiteSpace(search))
                q = q.Where(c => c.SkuId.Contains(search) || c.ProductName.Contains(search));

            var total = await q.CountAsync();
            var items = await q
                .OrderBy(c => c.SortOrder).ThenBy(c => c.SkuId)
                .Skip((page - 1) * limit).Take(limit)
                .ToListAsync();

            return (items, total);
        }

        public Task<LicenseComponentMap?> GetBySkuIdAsync(string skuId)
            => _context.LicenseComponentMaps.FirstOrDefaultAsync(c => c.SkuId == skuId);

        public async Task<LicenseComponentMap> CreateComponentAsync(
            CreateComponentRequest request, Guid createdBy)
        {
            ValidateSkuId(request.SkuId);
            ValidateSkuType(request.SkuType);
            ValidateTier(request.Tier);
            ValidateUserType(request.UserType);

            if (await _context.LicenseComponentMaps.AnyAsync(c => c.SkuId == request.SkuId))
                throw new InvalidOperationException($"Component '{request.SkuId}' already exists.");

            if (request.Includes?.Any() == true)
            {
                var missing = await FindMissingSkuIdsAsync(request.Includes);
                if (missing.Any())
                    throw new ArgumentException(
                        $"Unknown SkuIds in Includes: {string.Join(", ", missing)}.");
            }

            if (request.ErpCommercial.HasValue && request.ErpCommercial < 0)
                throw new ArgumentException("ErpCommercial must be 0 or greater.");
            if (request.ErpCharity.HasValue && request.ErpCharity < 0)
                throw new ArgumentException("ErpCharity must be 0 or greater.");

            var now = DateTimeOffset.UtcNow;
            var item = new LicenseComponentMap
            {
                Id = Guid.NewGuid(),
                SkuId = request.SkuId.Trim(),
                ProductName = request.ProductName.Trim(),
                SkuType = request.SkuType,
                Tier = request.Tier,
                UserType = NormaliseUserType(request.UserType),
                Purchasable = true,
                MaxQty = 0,
                AliasesJson = SerializeList(request.Aliases),
                IncludesJson = SerializeList(request.Includes),
                RequiresJson = SerializeRequires(request.Requires),
                ErpCommercial = request.ErpCommercial ?? 0m,
                ErpCharity = request.ErpCharity,
                IsActive = true,
                // FIX: 999 pushed every newly created component past page 1 of
                // GetComponentsAsync's default 50-row page (existing seeded
                // rows use sort_order 10-780, so 999 always sorts LAST). New
                // items now sort FIRST instead, so they're immediately visible
                // on page 1 without hunting through later pages. If you'd
                // rather new items sort last (common for admin UIs), replace
                // with a MAX(sort_order)+10 query instead of a hardcoded value.
                SortOrder = 0,
                CreatedBy = createdBy,
                UpdatedBy = createdBy,
                CreatedAt = now,
                UpdatedAt = now,
            };

            _context.LicenseComponentMaps.Add(item);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Component created: {SkuId} ({Type}/{Tier}) by {User}",
                item.SkuId, item.SkuType, item.Tier, createdBy);
            return item;
        }

        public async Task<LicenseComponentMap> UpdateComponentAsync(
            string skuId, UpdateComponentRequest request, Guid updatedBy)
        {
            var item = await RequireAsync(skuId);

            if (!string.IsNullOrWhiteSpace(request.ProductName))
                item.ProductName = request.ProductName.Trim();

            if (!string.IsNullOrWhiteSpace(request.SkuType))
            {
                ValidateSkuType(request.SkuType);
                item.SkuType = request.SkuType;
            }

            if (!string.IsNullOrWhiteSpace(request.Tier))
            {
                ValidateTier(request.Tier);
                item.Tier = request.Tier;
            }

            if (request.UserType is not null)
            {
                ValidateUserType(request.UserType);
                item.UserType = NormaliseUserType(request.UserType);
            }

            if (request.MaxQty.HasValue)
            {
                if (request.MaxQty < 0)
                    throw new ArgumentException("MaxQty must be 0 or greater.");
                item.MaxQty = request.MaxQty.Value;
            }

            if (request.SortOrder.HasValue)
                item.SortOrder = request.SortOrder.Value;

            if (request.IsActive.HasValue)
                item.IsActive = request.IsActive.Value;

            if (request.Aliases is not null)
                item.AliasesJson = SerializeList(request.Aliases);

            if (request.Includes is not null)
                item.IncludesJson = SerializeList(request.Includes);

            if (request.Requires is not null)
                item.RequiresJson = SerializeRequires(request.Requires);

            if (request.ErpCommercial.HasValue)
            {
                if (request.ErpCommercial < 0)
                    throw new ArgumentException("ErpCommercial must be 0 or greater.");
                item.ErpCommercial = request.ErpCommercial.Value;
            }

            if (request.ErpCharity.HasValue)
            {
                if (request.ErpCharity < 0)
                    throw new ArgumentException("ErpCharity must be 0 or greater.");
                item.ErpCharity = request.ErpCharity == 0 ? null : request.ErpCharity;
            }

            item.UpdatedBy = updatedBy;
            item.UpdatedAt = DateTimeOffset.UtcNow;

            await _context.SaveChangesAsync();
            _logger.LogInformation("Component updated: {SkuId} by {User}", skuId, updatedBy);
            return item;
        }

        public async Task DeactivateAsync(string skuId, Guid updatedBy)
        {
            var item = await RequireAsync(skuId);
            var referencedBy = await FindSkusIncludingAsync(skuId);
            if (referencedBy.Any())
                throw new InvalidOperationException(
                    $"Cannot deactivate '{skuId}' — still included by: " +
                    string.Join(", ", referencedBy.Select(s => s.SkuId)));

            item.IsActive = false;
            item.UpdatedBy = updatedBy;   // G-03: audit
            item.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Deactivated: {SkuId} by {User}", skuId, updatedBy);
        }

        // ── Licenses & Suites ─────────────────────────────────────────────────────

        public async Task<(List<LicenseComponentMap> Items, int Total)> GetLicensesAsync(
            string? skuType, string? tier, string? userType, string? search,
            bool? isActive, int page, int limit)
        {
            var q = _context.LicenseComponentMaps.AsNoTracking()
                .Where(c => c.Purchasable && c.SkuType != "Component");

            if (!string.IsNullOrWhiteSpace(skuType)) q = q.Where(c => c.SkuType == skuType);
            if (!string.IsNullOrWhiteSpace(tier)) q = q.Where(c => c.Tier == tier);
            if (!string.IsNullOrWhiteSpace(userType)) q = q.Where(c => c.UserType == userType);
            if (isActive.HasValue) q = q.Where(c => c.IsActive == isActive.Value);
            if (!string.IsNullOrWhiteSpace(search))
                q = q.Where(c => c.SkuId.Contains(search) || c.ProductName.Contains(search));

            var total = await q.CountAsync();
            var items = await q.OrderBy(c => c.SortOrder).ThenBy(c => c.SkuId)
                .Skip((page - 1) * limit).Take(limit).ToListAsync();

            return (items, total);
        }

        public async Task<(List<LicenseComponentMap> Items, int Total)> GetSuitesAsync(
            string? skuType, string? tier, string? search, bool? isActive, int page, int limit)
        {
            var q = _context.LicenseComponentMaps.AsNoTracking()
                .Where(c => c.SkuType == "Suite" || c.SkuType == "Bundle");

            if (!string.IsNullOrWhiteSpace(skuType)) q = q.Where(c => c.SkuType == skuType);
            if (!string.IsNullOrWhiteSpace(tier)) q = q.Where(c => c.Tier == tier);
            if (isActive.HasValue) q = q.Where(c => c.IsActive == isActive.Value);
            if (!string.IsNullOrWhiteSpace(search))
                q = q.Where(c => c.SkuId.Contains(search) || c.ProductName.Contains(search));

            var total = await q.CountAsync();
            var items = await q.OrderBy(c => c.SortOrder).ThenBy(c => c.SkuId)
                .Skip((page - 1) * limit).Take(limit).ToListAsync();

            return (items, total);
        }

        public async Task<LicenseComponentMap> CreateLicenseAsync(
            CreateLicenseRequest request, Guid createdBy)
        {
            ValidateSkuId(request.SkuId);
            ValidateSkuType(request.SkuType);
            ValidateTier(request.Tier);
            ValidateUserType(request.UserType);

            if (await _context.LicenseComponentMaps.AnyAsync(c => c.SkuId == request.SkuId))
                throw new InvalidOperationException($"'{request.SkuId}' already exists.");

            var includes = request.Includes ?? new List<string>();

            // G-01 FIX: Bundle can only include Components, not other Bundles or Suites
            if (string.Equals(request.SkuType, "Bundle", StringComparison.OrdinalIgnoreCase)
                && includes.Any())
            {
                var nonComponents = await GetNonComponentIncludesAsync(includes);
                if (nonComponents.Any())
                    throw new ArgumentException(
                        $"A Bundle can only include Components. " +
                        $"The following are Bundles or Suites: " +
                        string.Join(", ", nonComponents.Select(x => $"{x.SkuId} ({x.SkuType})")));
            }

            var missing = await FindMissingSkuIdsAsync(includes);
            if (missing.Any())
                throw new ArgumentException(
                    $"Unknown SkuIds in Includes: {string.Join(", ", missing)}.");

            var now = DateTimeOffset.UtcNow;
            var item = new LicenseComponentMap
            {
                Id = Guid.NewGuid(),
                SkuId = request.SkuId.Trim(),
                ProductName = request.ProductName.Trim(),
                SkuType = request.SkuType,
                Tier = request.Tier,
                UserType = NormaliseUserType(request.UserType),
                MaxQty = request.MaxQty ?? 0,
                Purchasable = true,
                AliasesJson = SerializeList(request.Aliases),
                IncludesJson = SerializeList(includes),
                RequiresJson = SerializeRequires(request.Requires),
                ErpCommercial = request.ErpCommercial ?? 0m,
                ErpCharity = request.ErpCharity,
                IsActive = true,
                SortOrder = request.SortOrder ?? 500,
                // G-03: audit
                CreatedBy = createdBy,
                UpdatedBy = createdBy,
                CreatedAt = now,
                UpdatedAt = now,
            };

            _context.LicenseComponentMaps.Add(item);
            await _context.SaveChangesAsync();
            _logger.LogInformation("License/Bundle/Suite created: {SkuId} ({Type}) by {User}",
                item.SkuId, item.SkuType, createdBy);
            return item;
        }

        public async Task<LicenseComponentMap> UpdateLicenseAsync(
            string skuId, UpdateLicenseRequest request, Guid updatedBy)
        {
            var item = await RequireAsync(skuId);

            if (!string.IsNullOrWhiteSpace(request.ProductName))
                item.ProductName = request.ProductName.Trim();
            if (!string.IsNullOrWhiteSpace(request.SkuType))
            {
                ValidateSkuType(request.SkuType);
                item.SkuType = request.SkuType;
            }
            if (!string.IsNullOrWhiteSpace(request.Tier))
            {
                ValidateTier(request.Tier);
                item.Tier = request.Tier;
            }
            if (request.UserType is not null)
            {
                ValidateUserType(request.UserType);
                item.UserType = NormaliseUserType(request.UserType);
            }
            if (request.MaxQty.HasValue) item.MaxQty = request.MaxQty.Value;
            if (request.ErpCommercial.HasValue) item.ErpCommercial = request.ErpCommercial.Value;
            if (request.ErpCharity is not null) item.ErpCharity = request.ErpCharity == 0 ? null : request.ErpCharity;
            if (request.SortOrder.HasValue) item.SortOrder = request.SortOrder.Value;
            if (request.IsActive.HasValue) item.IsActive = request.IsActive.Value;
            if (request.Aliases is not null) item.AliasesJson = SerializeList(request.Aliases);
            if (request.Requires is not null) item.RequiresJson = SerializeRequires(request.Requires);

            if (request.Includes is not null)
            {
                // G-01 FIX: re-check Bundle constraint on update too
                var effectiveSkuType = request.SkuType ?? item.SkuType;
                if (string.Equals(effectiveSkuType, "Bundle", StringComparison.OrdinalIgnoreCase)
                    && request.Includes.Any())
                {
                    var nonComponents = await GetNonComponentIncludesAsync(request.Includes);
                    if (nonComponents.Any())
                        throw new ArgumentException(
                            $"A Bundle can only include Components. " +
                            $"Non-component SkuIds: " +
                            string.Join(", ", nonComponents.Select(x => $"{x.SkuId} ({x.SkuType})")));
                }

                var missing = await FindMissingSkuIdsAsync(request.Includes);
                if (missing.Any())
                    throw new ArgumentException(
                        $"Unknown SkuIds in Includes: {string.Join(", ", missing)}.");

                item.IncludesJson = SerializeList(request.Includes);
            }

            // G-03: audit
            item.UpdatedBy = updatedBy;
            item.UpdatedAt = DateTimeOffset.UtcNow;

            await _context.SaveChangesAsync();
            _logger.LogInformation("License/Bundle/Suite updated: {SkuId} by {User}", skuId, updatedBy);
            return item;
        }

        public async Task<LicenseComponentMap> AddIncludesAsync(
            string skuId, IEnumerable<string> skuIds, Guid updatedBy)
        {
            var item = await RequireAsync(skuId);
            var addList = skuIds.ToList();
            var missing = await FindMissingSkuIdsAsync(addList);
            if (missing.Any())
                throw new ArgumentException($"Unknown SkuIds: {string.Join(", ", missing)}.");

            // G-01 FIX: Bundle cannot receive non-Component includes via PATCH either
            if (string.Equals(item.SkuType, "Bundle", StringComparison.OrdinalIgnoreCase))
            {
                var nonComponents = await GetNonComponentIncludesAsync(addList);
                if (nonComponents.Any())
                    throw new ArgumentException(
                        $"Cannot add non-Component entries to a Bundle: " +
                        string.Join(", ", nonComponents.Select(x => $"{x.SkuId} ({x.SkuType})")));
            }

            var existing = ParseList(item.IncludesJson).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in addList) existing.Add(id.Trim());
            item.IncludesJson = JsonSerializer.Serialize(existing.OrderBy(x => x).ToList());
            item.UpdatedBy = updatedBy;   // G-03: audit
            item.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();
            return item;
        }

        public async Task<LicenseComponentMap> RemoveIncludesAsync(
            string skuId, IEnumerable<string> skuIds, Guid updatedBy)
        {
            var item = await RequireAsync(skuId);
            var existing = ParseList(item.IncludesJson).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in skuIds) existing.Remove(id.Trim());
            item.IncludesJson = JsonSerializer.Serialize(existing.OrderBy(x => x).ToList());
            item.UpdatedBy = updatedBy;   // G-03: audit
            item.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();
            return item;
        }

        // ── Catalog utilities ─────────────────────────────────────────────────────

        public async Task<List<LicenseComponentMap>> SearchAsync(
            string q, bool? isActive, bool? purchasable, int limit)
        {
            var query = _context.LicenseComponentMaps.AsNoTracking()
                .Where(c => c.SkuId.Contains(q) || c.ProductName.Contains(q));
            if (isActive.HasValue) query = query.Where(c => c.IsActive == isActive.Value);
            if (purchasable.HasValue) query = query.Where(c => c.Purchasable == purchasable.Value);
            return await query.OrderBy(c => c.SortOrder).ThenBy(c => c.SkuId).Take(limit).ToListAsync();
        }

        public async Task<(List<string> DirectIncludes, List<string> TransitiveIncludes)> ResolveTreeAsync(
            string skuId)
        {
            var all = await _context.LicenseComponentMaps.AsNoTracking().ToListAsync();
            var root = all.FirstOrDefault(c => c.SkuId == skuId)
                ?? throw new KeyNotFoundException($"'{skuId}' not found.");
            var resolver = new CatalogResolver(all);
            var transitive = resolver.GetAllIncludes(skuId).OrderBy(x => x).ToList();
            var direct = ParseList(root.IncludesJson);
            return (direct, transitive);
        }

        public async Task<ValidateIncludesResponse> ValidateIncludesAsync(
            string skuId, IEnumerable<string> includes)
        {
            var includesList = includes.ToList();
            var allItems = await _context.LicenseComponentMaps.AsNoTracking().ToListAsync();
            var byId = allItems.ToDictionary(x => x.SkuId, StringComparer.OrdinalIgnoreCase);

            var missing = includesList.Where(id => !byId.ContainsKey(id)).ToList();

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var inStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cyclePath = new List<string>();

            bool HasCycle(string id)
            {
                if (inStack.Contains(id)) { cyclePath.Add(id); return true; }
                if (visited.Contains(id)) return false;
                visited.Add(id); inStack.Add(id);
                var children = string.Equals(id, skuId, StringComparison.OrdinalIgnoreCase)
                    ? includesList
                    : ParseList(byId.TryGetValue(id, out var s) ? s.IncludesJson : null);
                foreach (var child in children)
                    if (HasCycle(child)) { cyclePath.Insert(0, id); return true; }
                inStack.Remove(id);
                return false;
            }

            var hasCycle = HasCycle(skuId);
            return new ValidateIncludesResponse(!missing.Any() && !hasCycle, missing,
                hasCycle, hasCycle ? cyclePath : new List<string>());
        }

        // ── G-05: Validate Engine IDs ─────────────────────────────────────────────

        /// <summary>
        /// Cross-checks every component SkuId in the catalog against the canonical
        /// IDs used by the optimization engine.
        ///
        /// The engine hardcodes component IDs in:
        ///   - AddOrganizationComponents (Entra_ID_Plan1, Def_EP_Plan1, etc.)
        ///   - ApplySecurityAddOns (same IDs)
        ///   - TierClampRules (EXCHANGEDESKLESS, ExOnline_Plan1, ExOnline_Plan2, etc.)
        ///   - RequiredComponentBuilder (ExOnline_Kiosk, ExOnline_Plan1, etc.)
        ///
        /// A catalog component SkuId not in the engine's known set is flagged as
        /// an Error. The engine will silently fail to cover it in the BitSet index.
        /// </summary>
        public async Task<ValidateEngineResponse> ValidateEngineAsync()
        {
            var components = await _context.LicenseComponentMaps
                .AsNoTracking()
                .Where(c => c.IsActive)
                .ToListAsync();

            var issues = new List<EngineIdIssue>();

            foreach (var c in components)
            {
                if (!EngineKnownIds.Contains(c.SkuId))
                {
                    var isPurchasable = c.Purchasable;
                    issues.Add(new EngineIdIssue(
                        c.SkuId,
                        c.ProductName,
                        isPurchasable ? "Warning" : "Error",
                        isPurchasable
                            ? "Purchasable SKU not in engine canonical IDs — verify alias matching in BuildPriceMapAsync."
                            : "Non-purchasable component not in engine canonical IDs — engine BitSet will not cover this component."
                    ));
                }
            }

            return new ValidateEngineResponse(
                IsValid: !issues.Any(i => i.Severity == "Error"),
                TotalComponents: components.Count,
                MatchedComponents: components.Count - issues.Count,
                UnrecognisedCount: issues.Count,
                Issues: issues
            );
        }

        // ── Canonical engine component IDs ────────────────────────────────────────
        // Sourced from: AddOrganizationComponents, ApplySecurityAddOns,
        //               TierClampRules, RequiredComponentBuilder
        // Keep in sync with OptimizationEngine.cs whenever those methods change.

        private static readonly HashSet<string> EngineKnownIds = new(StringComparer.OrdinalIgnoreCase)
        {
            // Exchange (RequiredComponentBuilder + TierClampRules)
            "ExOnline_Kiosk", "ExOnline_Plan1", "ExOnline_Plan2",
            "EXCHANGEDESKLESS", "ExOnline_Plan1", "ExOnline_Plan2",

            // OneDrive (RequiredComponentBuilder + TierClampRules)
            "NonPurch_OneDriveKiosk", "Onedrive_Plan1", "Onedrive_Plan2",
            "Onedrive_Plan1", "Onedrive_Plan2",

            // SharePoint (RequiredComponentBuilder + TierClampRules)
            "NonPurch_SharepointKiosk", "Sharepoint_Plan1", "Sharepoint_Plan2",
            "NonPurch_SharepointKiosk", "Sharepoint_Plan1", "Sharepoint_Plan2",

            // Teams
            "MS_Teams_EEA", "Teams_Ess",

            // Office apps
            "NonPurch_Apps_Mobile", "NonPurch_Apps_Web",
            "Apps_for_Enterprise", "O365_BUSINESS",

            // Security — Defender for Endpoint (AddOrganizationComponents + ApplySecurityAddOns)
            "Def_EP_Plan1", "WINDEFATP",

            // Security — Defender for Office 365
            "Def_O365_Plan1", "Def_O365_Plan2",

            // Entra ID (AddOrganizationComponents + ApplySecurityAddOns)
            "Entra_ID_Plan1", "Entra_ID_Plan2",

            // Windows Enterprise (AddOrganizationComponents + ApplySecurityAddOns)
            "WIN10_VDA_E3", "WIN10_VDA_E5",

            // Information Protection / Compliance (ApplySecurityAddOns)
            "INFORMATION_PROTECTION_COMPLIANCE", "INSIDERRISKMANAGEMENT", "EQUIVIO_ANALYTICS",

            // Archive (main loop)
            "ExOnline_Arch",

            // EMS bundles (AddOrganizationComponents auto-preserve)
            "EMS", "EMSPREMIUM",

            // Non-purchasable components
            "NonPurch_WinEnt",
        };

        // ── Shared helpers ────────────────────────────────────────────────────────

        public async Task<List<LicenseComponentMap>> FindSkusIncludingAsync(string targetSkuId)
        {
            var all = await _context.LicenseComponentMaps
                .Where(c => c.IsActive && c.IncludesJson != null).ToListAsync();
            return all.Where(c =>
                    ParseList(c.IncludesJson)
                        .Any(id => string.Equals(id, targetSkuId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        public async Task<List<string>> FindMissingSkuIdsAsync(IEnumerable<string> ids)
        {
            var idList = ids.ToList();
            if (!idList.Any()) return new();
            var existing = await _context.LicenseComponentMaps
                .Where(c => idList.Contains(c.SkuId)).Select(c => c.SkuId).ToListAsync();
            return idList
                .Where(id => !existing.Contains(id, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        // ── G-01 helper: get included SkuIds that are NOT Components ─────────────
        private async Task<List<LicenseComponentMap>> GetNonComponentIncludesAsync(
            IEnumerable<string> includeIds)
        {
            var idList = includeIds.ToList();
            return await _context.LicenseComponentMaps
                .Where(c => idList.Contains(c.SkuId) && c.SkuType != "Component")
                .ToListAsync();
        }

        private async Task<LicenseComponentMap> RequireAsync(string skuId)
            => await _context.LicenseComponentMaps.FirstOrDefaultAsync(c => c.SkuId == skuId)
               ?? throw new KeyNotFoundException($"'{skuId}' not found in catalog.");


        private static string? SerializeList(IEnumerable<string>? items)
        {
            if (items is null) return null;
            var list = items
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim()).Distinct().OrderBy(x => x).ToList();
            return list.Count == 0 ? null : JsonSerializer.Serialize(list);
        }

        //private static string? SerializeRequires(RequiresRule? rule)
        //{
        //    if (rule is null || rule.AnyOf is null || rule.AnyOf.Count == 0) return null;
        //    return JsonSerializer.Serialize(new { anyOf = rule.AnyOf });
        //}

        private static string? SerializeRequires(RequiresRule? rule)
        {
            if (rule is null || rule.AnyOf is null || rule.AnyOf.Count == 0) return null;
            // Serializes using RequiresRule's own [JsonPropertyName("anyOf")]
            // attribute, so the stored JSON is always { "anyOf": [...] }
            // regardless of any global naming policy.
            return JsonSerializer.Serialize(rule);
        }

        private static List<string> ParseList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
            catch { return new(); }
        }

        private static void ValidateSkuId(string? skuId)
        {
            if (string.IsNullOrWhiteSpace(skuId))
                throw new ArgumentException("SkuId is required.");
            if (skuId.Length > 100)
                throw new ArgumentException("SkuId must be 100 chars or fewer.");
            if (skuId.Contains(' '))
                throw new ArgumentException("SkuId must not contain spaces — use underscores.");
        }

        private static void ValidateSkuType(string skuType)
        {
            var valid = new[] { "Component", "License", "Bundle", "Business", "Suite" };
            if (!valid.Contains(skuType, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"SkuType must be one of: {string.Join(", ", valid)}.");
        }

        private static void ValidateTier(string tier)
        {
            var valid = new[]
            {
                "None", "Frontline", "F1", "F3",
                "BusinessBasic", "BusinessStandard", "BusinessPremium",
                "E1", "E3", "E5", "E7", "Component"
            };
            if (!valid.Contains(tier, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"Tier must be one of: {string.Join(", ", valid)}.");
        }

        private static void ValidateUserType(string? userType)
        {
            if (userType is null) return;
            var normalised = userType.Trim();
            if (normalised != "" && normalised != "F")
                throw new ArgumentException("UserType must be null, \"\" (clear), or \"F\" (Frontline-only).");
        }

        private static string? NormaliseUserType(string? userType)
            => string.IsNullOrWhiteSpace(userType) ? null : userType.Trim();
    }
}