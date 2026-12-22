using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION SETTINGS SERVICE — 5-level hierarchical resolution
    //
    // Resolution priority (highest → lowest):
    //   1. User       — tenant_user_id set
    //   2. Tenant     — tenant_id set
    //   3. Reseller   — reseller_id set
    //   4. SuperAdmin — scope = 'superadmin' (global platform row)
    //   5. System     — PlatformDefaults (hardcoded, never in DB)
    //
    // "null field = inherit from parent" pattern throughout.
    // ══════════════════════════════════════════════════════════════════════════════
    public class OptimizationSettingsService : IOptimizationSettingsService
    {
        // ── System defaults (Level 5 — final fallback, never in DB) ──────────────
        private static readonly ResolvedOptimizationSettings SystemDefaults = new()
        {
            ExchangeKioskMaxGb = 2m,
            ExchangePlan1MaxGb = 50m,
            OneDriveKioskMaxGb = 2m,
            OneDrivePlan1MaxGb = 1024m,
            ActiveThresholdDays = 30,
            IdleThresholdDays = 90,
            LongIdleThresholdDays = 180,
            InactiveUserAction = "Downgrade",
            AllowFrontlineDowngrade = true,
            MinimumTierFloor = null,
            TenantType = null,
            IsCharity = false,
            IsEducation = false,
            DefenderEndpoint = "Auto",
            DefenderOffice365 = "Auto",
            EntraId = "Auto",
            Intune = "Auto",
            WindowsEnterprise = "Auto",
            SharePointUsage = "Auto",
            InformationProtection = false,
            InsiderRiskManagement = false,
            EDiscoveryAudit = false,
            LocalOfficeUsage = false,
        };

        private readonly LicenseDbContext _context;
        private readonly ILogger<OptimizationSettingsService> _logger;

        public OptimizationSettingsService(
            LicenseDbContext context,
            ILogger<OptimizationSettingsService> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // RESOLUTION
        // ══════════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Tenant-level resolution: Tenant → Reseller → SuperAdmin → System.
        /// Used by the engine before it enters the per-user loop.
        /// </summary>
        public async Task<ResolvedOptimizationSettings> ResolveAsync(
            Guid tenantId, Guid resellerId)
        {
            var rows = await LoadRowsAsync(null, tenantId, resellerId);
            return Resolve(null, rows);
        }

        /// <summary>
        /// Full 5-level resolution including User scope.
        /// Used by the engine inside the per-user loop.
        /// </summary>
        public async Task<ResolvedOptimizationSettings> ResolveForUserAsync(
            Guid tenantUserId, Guid tenantId, Guid resellerId)
        {
            var rows = await LoadRowsAsync(tenantUserId, tenantId, resellerId);
            return Resolve(tenantUserId, rows);
        }

        /// <summary>Resolve and return per-field source map for the admin UI.</summary>
        public async Task<ResolvedSettingsResponse> ResolveWithSourcesAsync(
            Guid? tenantUserId, Guid tenantId, Guid resellerId)
        {
            var rows = await LoadRowsAsync(tenantUserId, tenantId, resellerId);
            var resolved = Resolve(tenantUserId, rows);

            var userRow = rows.FirstOrDefault(s => s.Scope == "user");
            var tenantRow = rows.FirstOrDefault(s => s.Scope == "tenant");
            var resellerRow = rows.FirstOrDefault(s => s.Scope == "reseller");
            var superAdminRow = rows.FirstOrDefault(s => s.Scope == "superadmin");

            // Build per-field source map
            var sources = new Dictionary<string, string>();
            void MapField(string fieldName,
                Func<OptimizationSettings, object?> get)
            {
                sources[fieldName] =
                    (userRow != null && get(userRow) != null) ? "user" :
                    (tenantRow != null && get(tenantRow) != null) ? "tenant" :
                    (resellerRow != null && get(resellerRow) != null) ? "reseller" :
                    (superAdminRow != null && get(superAdminRow) != null) ? "superadmin" :
                                                                            "system";
            }

            MapField(nameof(resolved.ExchangeKioskMaxGb), s => s.ExchangeKioskMaxGb);
            MapField(nameof(resolved.ExchangePlan1MaxGb), s => s.ExchangePlan1MaxGb);
            MapField(nameof(resolved.OneDriveKioskMaxGb), s => s.OneDriveKioskMaxGb);
            MapField(nameof(resolved.OneDrivePlan1MaxGb), s => s.OneDrivePlan1MaxGb);
            MapField(nameof(resolved.ActiveThresholdDays), s => s.ActiveThresholdDays);
            MapField(nameof(resolved.IdleThresholdDays), s => s.IdleThresholdDays);
            MapField(nameof(resolved.LongIdleThresholdDays), s => s.LongIdleThresholdDays);
            MapField(nameof(resolved.InactiveUserAction), s => s.InactiveUserAction);
            MapField(nameof(resolved.AllowFrontlineDowngrade), s => s.AllowFrontlineDowngrade);
            MapField(nameof(resolved.MinimumTierFloor), s => s.MinimumTierFloor);
            MapField(nameof(resolved.TenantType), s => s.TenantType);
            MapField(nameof(resolved.IsCharity), s => s.IsCharity);
            MapField(nameof(resolved.IsEducation), s => s.IsEducation);
            MapField(nameof(resolved.DefenderEndpoint), s => s.DefenderEndpoint);
            MapField(nameof(resolved.DefenderOffice365), s => s.DefenderOffice365);
            MapField(nameof(resolved.EntraId), s => s.EntraId);
            MapField(nameof(resolved.Intune), s => s.Intune);
            MapField(nameof(resolved.WindowsEnterprise), s => s.WindowsEnterprise);
            MapField(nameof(resolved.SharePointUsage), s => s.SharePointUsage);
            MapField(nameof(resolved.InformationProtection), s => s.InformationProtection);
            MapField(nameof(resolved.InsiderRiskManagement), s => s.InsiderRiskManagement);
            MapField(nameof(resolved.EDiscoveryAudit), s => s.EDiscoveryAudit);
            MapField(nameof(resolved.LocalOfficeUsage), s => s.LocalOfficeUsage);

            var effectiveScope =
                userRow != null ? "user" :
                tenantRow != null ? "tenant" :
                resellerRow != null ? "reseller" :
                superAdminRow != null ? "superadmin" :
                                        "system";

            return new ResolvedSettingsResponse
            {
                Resolved = resolved,
                FieldSources = sources,
                EffectiveScope = effectiveScope
            };
        }

        // ══════════════════════════════════════════════════════════════════════════
        // CRUD
        // ══════════════════════════════════════════════════════════════════════════

        public async Task<OptimizationSettingsDto?> GetAsync(
            string scope, Guid? resellerId, Guid? tenantId, Guid? userId)
        {
            var row = await FindExistingAsync(scope, resellerId, tenantId, userId);
            return row is null ? null : MapToDto(row);
        }

        /// <summary>
        /// Row-cascade fallback: user → tenant → reseller → superadmin → system.
        /// Returns the first whole row found (no per-field merging — see
        /// ResolveWithSourcesAsync for the merged version used by the engine).
        /// The reseller step is skipped when resellerId is not supplied, since
        /// there's nothing to look up — the cascade simply continues to superadmin.
        /// </summary>
        public async Task<OptimizationSettingsDto> GetEffectiveRawAsync(
            string requestedScope, Guid? resellerId, Guid? tenantId, Guid? userId)
        {
            OptimizationSettingsDto? dto;

            if (requestedScope == "user")
            {
                dto = await GetAsync("user", null, tenantId, userId);
                if (dto is not null) return dto;
            }

            if (requestedScope is "user" or "tenant")
            {
                dto = await GetAsync("tenant", null, tenantId, null);
                if (dto is not null) return dto;
            }

            if (requestedScope is "user" or "tenant" or "reseller")
            {
                dto = await GetAsync("reseller", resellerId, null, null);
                if (dto is not null) return dto;
            }

            // superadmin — final DB-backed fallback for every requested scope
            dto = await GetAsync("superadmin", null, null, null);
            if (dto is not null) return dto;

            _logger.LogInformation(
                "OptimizationSettings — no row found for {Scope} (reseller={ResellerId}, " +
                "tenant={TenantId}, user={UserId}) at any level. Returning system defaults.",
                requestedScope, resellerId, tenantId, userId);

            return BuildDefaultDto();
        }

        /// <summary>
        /// Synthetic settings row representing hardcoded system defaults —
        /// used only when nothing exists in the DB at any scope in the chain.
        /// Scope = "system" so callers can tell this apart from a real DB row.
        /// </summary>
        private static OptimizationSettingsDto BuildDefaultDto() => new()
        {
            Id = Guid.Empty,
            Scope = "system",
            ResellerId = null,
            TenantId = null,
            UserId = null,
            IsActive = true,
            CreatedBy = null,
            UpdatedBy = null,
            UpdatedAt = DateTimeOffset.UtcNow,

            ExchangeKioskMaxGb = SystemDefaults.ExchangeKioskMaxGb,
            ExchangePlan1MaxGb = SystemDefaults.ExchangePlan1MaxGb,
            OneDriveKioskMaxGb = SystemDefaults.OneDriveKioskMaxGb,
            OneDrivePlan1MaxGb = SystemDefaults.OneDrivePlan1MaxGb,
            ActiveThresholdDays = SystemDefaults.ActiveThresholdDays,
            IdleThresholdDays = SystemDefaults.IdleThresholdDays,
            LongIdleThresholdDays = SystemDefaults.LongIdleThresholdDays,
            InactiveUserAction = SystemDefaults.InactiveUserAction,
            AllowFrontlineDowngrade = SystemDefaults.AllowFrontlineDowngrade,
            MinimumTierFloor = SystemDefaults.MinimumTierFloor,
            TenantType = SystemDefaults.TenantType,
            IsCharity = SystemDefaults.IsCharity,
            IsEducation = SystemDefaults.IsEducation,
            DefenderEndpoint = SystemDefaults.DefenderEndpoint,
            DefenderOffice365 = SystemDefaults.DefenderOffice365,
            EntraId = SystemDefaults.EntraId,
            Intune = SystemDefaults.Intune,
            WindowsEnterprise = SystemDefaults.WindowsEnterprise,
            SharePointUsage = SystemDefaults.SharePointUsage,
            InformationProtection = SystemDefaults.InformationProtection,
            InsiderRiskManagement = SystemDefaults.InsiderRiskManagement,
            EDiscoveryAudit = SystemDefaults.EDiscoveryAudit,
            LocalOfficeUsage = SystemDefaults.LocalOfficeUsage,
        };

        public async Task<List<OptimizationSettingsDto>> GetAllAsync(
            string scope, Guid? scopeEntityId = null)
        {
            var q = _context.OptimizationSettings.Where(s => s.IsActive && s.Scope == scope);

            q = scope switch
            {
                "reseller" when scopeEntityId.HasValue => q.Where(s => s.ResellerId == scopeEntityId),
                "tenant" when scopeEntityId.HasValue => q.Where(s => s.TenantId == scopeEntityId),
                "user" when scopeEntityId.HasValue => q.Where(s => s.TenantUserId == scopeEntityId),
                _ => q
            };

            var rows = await q.OrderByDescending(s => s.UpdatedAt).ToListAsync();
            return rows.Select(MapToDto).ToList();
        }

        public async Task<OptimizationSettingsDto> UpsertAsync(
            UpsertOptimizationSettingsRequest request, Guid updatedBy)
        {
            ValidateRequest(request);

            var now = DateTimeOffset.UtcNow;
            var existing = await FindExistingAsync(
                request.Scope, request.ResellerId, request.TenantId, request.UserId);

            if (existing is not null)
            {
                Apply(existing, request);
                existing.UpdatedBy = updatedBy;
                existing.UpdatedAt = now;
            }
            else
            {
                existing = new OptimizationSettings
                {
                    Id = Guid.NewGuid(),
                    Scope = request.Scope,
                    ResellerId = request.Scope is "reseller" or "tenant" or "user" ? request.ResellerId : null,
                    TenantId = request.Scope is "tenant" or "user" ? request.TenantId : null,
                    TenantUserId = request.Scope == "user" ? request.UserId : null,
                    IsActive = true,
                    CreatedBy = updatedBy,
                    UpdatedBy = updatedBy,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                Apply(existing, request);
                _context.OptimizationSettings.Add(existing);
            }

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "OptimizationSettings upserted — scope={Scope} reseller={R} tenant={T} user={U} by {By}",
                existing.Scope, existing.ResellerId, existing.TenantId,
                existing.TenantUserId, updatedBy);

            return MapToDto(existing);
        }

        public async Task DeactivateAsync(Guid id, Guid updatedBy)
        {
            var row = await _context.OptimizationSettings.FindAsync(id)
                ?? throw new KeyNotFoundException($"Settings row '{id}' not found.");
            row.IsActive = false;
            row.UpdatedBy = updatedBy;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();
        }

        /// <summary>
        /// Copy settings from one scope to multiple entities at the next scope level.
        /// e.g. push reseller settings down to a list of tenant IDs.
        /// </summary>
        public async Task<int> PropagateDownAsync(
            string fromScope, Guid fromEntityId,
            string toScope, IEnumerable<Guid> toEntityIds,
            Guid updatedBy)
        {
            var source = fromScope switch
            {
                "superadmin" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "superadmin"),
                "reseller" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "reseller"
                                           && s.ResellerId == fromEntityId),
                "tenant" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "tenant"
                                           && s.TenantId == fromEntityId),
                _ => throw new ArgumentException($"Invalid fromScope '{fromScope}'.")
            };

            if (source is null)
                throw new KeyNotFoundException(
                    $"No active settings found at scope '{fromScope}' for entity '{fromEntityId}'.");

            int count = 0;
            foreach (var entityId in toEntityIds)
            {
                var req = ToUpsertRequest(source, toScope, entityId);
                await UpsertAsync(req, updatedBy);
                count++;
            }

            _logger.LogInformation(
                "Settings propagated from {From}/{FromId} to {Count} {To} entities by {By}",
                fromScope, fromEntityId, count, toScope, updatedBy);

            return count;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PRIVATE HELPERS
        // ══════════════════════════════════════════════════════════════════════════

        private async Task<List<OptimizationSettings>> LoadRowsAsync(
            Guid? tenantUserId, Guid tenantId, Guid resellerId)
        {
            return await _context.OptimizationSettings
                .Where(s => s.IsActive && (
                    (s.Scope == "user" && tenantUserId.HasValue && s.TenantUserId == tenantUserId) ||
                    (s.Scope == "tenant" && s.TenantId == tenantId) ||
                    (s.Scope == "reseller" && s.ResellerId == resellerId) ||
                     s.Scope == "superadmin"))
                .ToListAsync();
        }

        private static ResolvedOptimizationSettings Resolve(
            Guid? tenantUserId,
            List<OptimizationSettings> rows)
        {
            var userRow = tenantUserId.HasValue
                ? rows.FirstOrDefault(s => s.Scope == "user")
                : null;
            var tenantRow = rows.FirstOrDefault(s => s.Scope == "tenant");
            var resellerRow = rows.FirstOrDefault(s => s.Scope == "reseller");
            var superAdminRow = rows.FirstOrDefault(s => s.Scope == "superadmin");

            // ── Pick helpers: highest-priority non-null value wins ─────────────────
            T Pick<T>(Func<OptimizationSettings, T?> get, T fallback) where T : struct
            {
                if (userRow != null && get(userRow) is T u) return u;
                if (tenantRow != null && get(tenantRow) is T t) return t;
                if (resellerRow != null && get(resellerRow) is T r) return r;
                if (superAdminRow != null && get(superAdminRow) is T sa) return sa;
                return fallback;
            }

            string? PickStr(Func<OptimizationSettings, string?> get, string? fallback)
            {
                if (userRow != null && get(userRow) is string u) return u;
                if (tenantRow != null && get(tenantRow) is string t) return t;
                if (resellerRow != null && get(resellerRow) is string r) return r;
                if (superAdminRow != null && get(superAdminRow) is string sa) return sa;
                return fallback;
            }

            var resolvedFrom =
                userRow != null ? "user" :
                tenantRow != null ? "tenant" :
                resellerRow != null ? "reseller" :
                superAdminRow != null ? "superadmin" :
                                        "system";

            return new ResolvedOptimizationSettings
            {
                ExchangeKioskMaxGb = Pick(s => s.ExchangeKioskMaxGb, SystemDefaults.ExchangeKioskMaxGb),
                ExchangePlan1MaxGb = Pick(s => s.ExchangePlan1MaxGb, SystemDefaults.ExchangePlan1MaxGb),
                OneDriveKioskMaxGb = Pick(s => s.OneDriveKioskMaxGb, SystemDefaults.OneDriveKioskMaxGb),
                OneDrivePlan1MaxGb = Pick(s => s.OneDrivePlan1MaxGb, SystemDefaults.OneDrivePlan1MaxGb),
                ActiveThresholdDays = Pick(s => s.ActiveThresholdDays, SystemDefaults.ActiveThresholdDays),
                IdleThresholdDays = Pick(s => s.IdleThresholdDays, SystemDefaults.IdleThresholdDays),
                LongIdleThresholdDays = Pick(s => s.LongIdleThresholdDays, SystemDefaults.LongIdleThresholdDays),
                AllowFrontlineDowngrade = Pick(s => s.AllowFrontlineDowngrade, SystemDefaults.AllowFrontlineDowngrade),
                IsCharity = Pick(s => s.IsCharity, SystemDefaults.IsCharity),
                IsEducation = Pick(s => s.IsEducation, SystemDefaults.IsEducation),
                InformationProtection = Pick(s => s.InformationProtection, SystemDefaults.InformationProtection),
                InsiderRiskManagement = Pick(s => s.InsiderRiskManagement, SystemDefaults.InsiderRiskManagement),
                EDiscoveryAudit = Pick(s => s.EDiscoveryAudit, SystemDefaults.EDiscoveryAudit),
                LocalOfficeUsage = Pick(s => s.LocalOfficeUsage, SystemDefaults.LocalOfficeUsage),

                InactiveUserAction = PickStr(s => s.InactiveUserAction, SystemDefaults.InactiveUserAction)!,
                MinimumTierFloor = PickStr(s => s.MinimumTierFloor, SystemDefaults.MinimumTierFloor),
                TenantType = PickStr(s => s.TenantType, SystemDefaults.TenantType),
                DefenderEndpoint = PickStr(s => s.DefenderEndpoint, SystemDefaults.DefenderEndpoint)!,
                DefenderOffice365 = PickStr(s => s.DefenderOffice365, SystemDefaults.DefenderOffice365)!,
                EntraId = PickStr(s => s.EntraId, SystemDefaults.EntraId)!,
                Intune = PickStr(s => s.Intune, SystemDefaults.Intune)!,
                WindowsEnterprise = PickStr(s => s.WindowsEnterprise, SystemDefaults.WindowsEnterprise)!,
                SharePointUsage = PickStr(s => s.SharePointUsage, SystemDefaults.SharePointUsage)!,

                ResolvedFrom = resolvedFrom,
            };
        }

        private async Task<OptimizationSettings?> FindExistingAsync(
            string scope, Guid? resellerId, Guid? tenantId, Guid? userId)
            => scope switch
            {
                "superadmin" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "superadmin"),
                "reseller" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "reseller"
                                           && s.ResellerId == resellerId),
                "tenant" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "tenant"
                                           && s.TenantId == tenantId),
                "user" => await _context.OptimizationSettings
                    .FirstOrDefaultAsync(s => s.IsActive && s.Scope == "user"
                                           && s.TenantUserId == userId),
                _ => throw new ArgumentException($"Invalid scope '{scope}'.")
            };

        private static void Apply(OptimizationSettings row, UpsertOptimizationSettingsRequest r)
        {
            if (r.ExchangeKioskMaxGb.HasValue) row.ExchangeKioskMaxGb = r.ExchangeKioskMaxGb;
            if (r.ExchangePlan1MaxGb.HasValue) row.ExchangePlan1MaxGb = r.ExchangePlan1MaxGb;
            if (r.OneDriveKioskMaxGb.HasValue) row.OneDriveKioskMaxGb = r.OneDriveKioskMaxGb;
            if (r.OneDrivePlan1MaxGb.HasValue) row.OneDrivePlan1MaxGb = r.OneDrivePlan1MaxGb;
            if (r.ActiveThresholdDays.HasValue) row.ActiveThresholdDays = r.ActiveThresholdDays;
            if (r.IdleThresholdDays.HasValue) row.IdleThresholdDays = r.IdleThresholdDays;
            if (r.LongIdleThresholdDays.HasValue) row.LongIdleThresholdDays = r.LongIdleThresholdDays;
            if (r.AllowFrontlineDowngrade.HasValue) row.AllowFrontlineDowngrade = r.AllowFrontlineDowngrade;
            if (r.IsCharity.HasValue) row.IsCharity = r.IsCharity;
            if (r.IsEducation.HasValue) row.IsEducation = r.IsEducation;
            if (r.InformationProtection.HasValue) row.InformationProtection = r.InformationProtection;
            if (r.InsiderRiskManagement.HasValue) row.InsiderRiskManagement = r.InsiderRiskManagement;
            if (r.EDiscoveryAudit.HasValue) row.EDiscoveryAudit = r.EDiscoveryAudit;
            if (r.LocalOfficeUsage.HasValue) row.LocalOfficeUsage = r.LocalOfficeUsage;
            if (r.InactiveUserAction is not null) row.InactiveUserAction = r.InactiveUserAction;
            if (r.MinimumTierFloor is not null) row.MinimumTierFloor = r.MinimumTierFloor;
            if (r.TenantType is not null) row.TenantType = r.TenantType;
            if (r.DefenderEndpoint is not null) row.DefenderEndpoint = r.DefenderEndpoint;
            if (r.DefenderOffice365 is not null) row.DefenderOffice365 = r.DefenderOffice365;
            if (r.EntraId is not null) row.EntraId = r.EntraId;
            if (r.Intune is not null) row.Intune = r.Intune;
            if (r.WindowsEnterprise is not null) row.WindowsEnterprise = r.WindowsEnterprise;
            if (r.SharePointUsage is not null) row.SharePointUsage = r.SharePointUsage;
        }

        private static void ValidateRequest(UpsertOptimizationSettingsRequest r)
        {
            if (r.Scope is not ("superadmin" or "reseller" or "tenant" or "user"))
                throw new ArgumentException("Scope must be: superadmin | reseller | tenant | user.");

            if (r.Scope == "reseller" && r.ResellerId is null)
                throw new ArgumentException("ResellerId is required for reseller scope.");
            if (r.Scope is "tenant" or "user" && r.TenantId is null)
                throw new ArgumentException("TenantId is required for tenant/user scope.");
            if (r.Scope == "user" && r.UserId is null)
                throw new ArgumentException("UserId is required for user scope.");

            if (r.ExchangeKioskMaxGb.HasValue && r.ExchangePlan1MaxGb.HasValue
                && r.ExchangeKioskMaxGb >= r.ExchangePlan1MaxGb)
                throw new ArgumentException("ExchangeKioskMaxGb must be less than ExchangePlan1MaxGb.");

            if (r.OneDriveKioskMaxGb.HasValue && r.OneDrivePlan1MaxGb.HasValue
                && r.OneDriveKioskMaxGb >= r.OneDrivePlan1MaxGb)
                throw new ArgumentException("OneDriveKioskMaxGb must be less than OneDrivePlan1MaxGb.");

            if (r.ActiveThresholdDays.HasValue && r.IdleThresholdDays.HasValue
                && r.ActiveThresholdDays >= r.IdleThresholdDays)
                throw new ArgumentException("ActiveThresholdDays must be less than IdleThresholdDays.");

            var validActions = new[] { "Remove", "Downgrade", "Flag" };
            if (r.InactiveUserAction is not null && !validActions.Contains(r.InactiveUserAction))
                throw new ArgumentException($"InactiveUserAction must be: {string.Join(" | ", validActions)}.");

            var validSecPlans = new[] { "Auto", "Ignore", "Plan1", "Plan2" };
            foreach (var (field, val) in new[]
            {
                ("DefenderEndpoint",  r.DefenderEndpoint),
                ("DefenderOffice365", r.DefenderOffice365),
                ("EntraId",           r.EntraId),
                ("Intune",            r.Intune),
            })
                if (val is not null && !validSecPlans.Contains(val))
                    throw new ArgumentException($"{field} must be: {string.Join(" | ", validSecPlans)}.");

            var validEnv = new[] { "Auto", "Ignore", "Required" };
            foreach (var (field, val) in new[]
            {
                ("WindowsEnterprise", r.WindowsEnterprise),
                ("SharePointUsage",   r.SharePointUsage),
            })
                if (val is not null && !validEnv.Contains(val))
                    throw new ArgumentException($"{field} must be: {string.Join(" | ", validEnv)}.");
        }

        private static OptimizationSettingsDto MapToDto(OptimizationSettings s) => new()
        {
            Id = s.Id,
            Scope = s.Scope,
            ResellerId = s.ResellerId,
            TenantId = s.TenantId,
            UserId = s.TenantUserId,
            IsActive = s.IsActive,
            CreatedBy = s.CreatedBy,
            UpdatedBy = s.UpdatedBy,
            UpdatedAt = s.UpdatedAt,
            ExchangeKioskMaxGb = s.ExchangeKioskMaxGb,
            ExchangePlan1MaxGb = s.ExchangePlan1MaxGb,
            OneDriveKioskMaxGb = s.OneDriveKioskMaxGb,
            OneDrivePlan1MaxGb = s.OneDrivePlan1MaxGb,
            ActiveThresholdDays = s.ActiveThresholdDays,
            IdleThresholdDays = s.IdleThresholdDays,
            LongIdleThresholdDays = s.LongIdleThresholdDays,
            InactiveUserAction = s.InactiveUserAction,
            AllowFrontlineDowngrade = s.AllowFrontlineDowngrade,
            MinimumTierFloor = s.MinimumTierFloor,
            TenantType = s.TenantType,
            IsCharity = s.IsCharity,
            IsEducation = s.IsEducation,
            DefenderEndpoint = s.DefenderEndpoint,
            DefenderOffice365 = s.DefenderOffice365,
            EntraId = s.EntraId,
            Intune = s.Intune,
            WindowsEnterprise = s.WindowsEnterprise,
            SharePointUsage = s.SharePointUsage,
            InformationProtection = s.InformationProtection,
            InsiderRiskManagement = s.InsiderRiskManagement,
            EDiscoveryAudit = s.EDiscoveryAudit,
            LocalOfficeUsage = s.LocalOfficeUsage,
        };

        private static UpsertOptimizationSettingsRequest ToUpsertRequest(
            OptimizationSettings src, string toScope, Guid entityId)
        {
            var r = new UpsertOptimizationSettingsRequest { Scope = toScope };
            if (toScope is "reseller" or "tenant" or "user") r.ResellerId = src.ResellerId;
            if (toScope is "tenant" or "user") r.TenantId = toScope == "user" ? src.TenantId : entityId;
            if (toScope == "user") r.UserId = entityId;
            else if (toScope == "tenant") r.TenantId = entityId;
            else if (toScope == "reseller") r.ResellerId = entityId;

            r.ExchangeKioskMaxGb = src.ExchangeKioskMaxGb;
            r.ExchangePlan1MaxGb = src.ExchangePlan1MaxGb;
            r.OneDriveKioskMaxGb = src.OneDriveKioskMaxGb;
            r.OneDrivePlan1MaxGb = src.OneDrivePlan1MaxGb;
            r.ActiveThresholdDays = src.ActiveThresholdDays;
            r.IdleThresholdDays = src.IdleThresholdDays;
            r.LongIdleThresholdDays = src.LongIdleThresholdDays;
            r.AllowFrontlineDowngrade = src.AllowFrontlineDowngrade;
            r.IsCharity = src.IsCharity;
            r.IsEducation = src.IsEducation;
            r.InformationProtection = src.InformationProtection;
            r.InsiderRiskManagement = src.InsiderRiskManagement;
            r.EDiscoveryAudit = src.EDiscoveryAudit;
            r.LocalOfficeUsage = src.LocalOfficeUsage;
            r.InactiveUserAction = src.InactiveUserAction;
            r.MinimumTierFloor = src.MinimumTierFloor;
            r.TenantType = src.TenantType;
            r.DefenderEndpoint = src.DefenderEndpoint;
            r.DefenderOffice365 = src.DefenderOffice365;
            r.EntraId = src.EntraId;
            r.Intune = src.Intune;
            r.WindowsEnterprise = src.WindowsEnterprise;
            r.SharePointUsage = src.SharePointUsage;
            return r;
        }
    }
}
