using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    public class OptimizationSettingsService : IOptimizationSettingsService
    {
        // Hardcoded fallback — matches original DetermineExchangePlan values.
        // Only used if no platform row exists in DB.
        private static readonly ResolvedOptimizationSettings PlatformDefaults = new()
        {
            ExchangeKioskMaxGb = 2m,
            ExchangePlan1MaxGb = 50m,
            ActiveThresholdDays = 30,
            IdleThresholdDays = 90,
            LongIdleThresholdDays = 180,
            InactiveUserAction = "Downgrade",
            AllowFrontlineDowngrade = true,
            MinimumTierFloor = null,
            ResolvedFrom = "platform_default"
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
        // ResolveAsync — Tenant → Reseller → Platform waterfall
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<ResolvedOptimizationSettings> ResolveAsync(Guid tenantId, Guid resellerId)
        {
            var rows = await _context.OptimizationSettings
                .Where(s =>
                    s.IsActive &&
                    (
                        (s.Scope == "tenant" && s.TenantId == tenantId) ||
                        (s.Scope == "reseller" && s.ResellerId == resellerId) ||
                         s.Scope == "platform"
                    ))
                .ToListAsync();

            var tenantRow = rows.FirstOrDefault(s => s.Scope == "tenant");
            var resellerRow = rows.FirstOrDefault(s => s.Scope == "reseller");
            var platformRow = rows.FirstOrDefault(s => s.Scope == "platform");

            // Pick first non-null value: Tenant → Reseller → Platform → default
            T Pick<T>(Func<OptimizationSettings, T?> get, T fallback) where T : struct
            {
                if (tenantRow is not null && get(tenantRow) is T t) return t;
                if (resellerRow is not null && get(resellerRow) is T r) return r;
                if (platformRow is not null && get(platformRow) is T p) return p;
                return fallback;
            }

            string? PickStr(Func<OptimizationSettings, string?> get, string? fallback)
            {
                if (tenantRow is not null && get(tenantRow) is string t) return t;
                if (resellerRow is not null && get(resellerRow) is string r) return r;
                if (platformRow is not null && get(platformRow) is string p) return p;
                return fallback;
            }

            var resolved = new ResolvedOptimizationSettings
            {
                ExchangeKioskMaxGb = Pick(s => s.ExchangeKioskMaxGb, PlatformDefaults.ExchangeKioskMaxGb),
                ExchangePlan1MaxGb = Pick(s => s.ExchangePlan1MaxGb, PlatformDefaults.ExchangePlan1MaxGb),
                ActiveThresholdDays = Pick(s => s.ActiveThresholdDays, PlatformDefaults.ActiveThresholdDays),
                IdleThresholdDays = Pick(s => s.IdleThresholdDays, PlatformDefaults.IdleThresholdDays),
                LongIdleThresholdDays = Pick(s => s.LongIdleThresholdDays, PlatformDefaults.LongIdleThresholdDays),
                AllowFrontlineDowngrade = Pick(s => s.AllowFrontlineDowngrade, PlatformDefaults.AllowFrontlineDowngrade),
                InactiveUserAction = PickStr(s => s.InactiveUserAction, PlatformDefaults.InactiveUserAction)!,
                MinimumTierFloor = PickStr(s => s.MinimumTierFloor, PlatformDefaults.MinimumTierFloor),
                ResolvedFrom = tenantRow is not null ? "tenant"
                                        : resellerRow is not null ? "reseller"
                                        : platformRow is not null ? "platform"
                                        : "platform_default"
            };

            _logger.LogDebug(
                "OptimizationSettings resolved for tenant {TenantId} — level: {Level}, " +
                "ExchangeKioskMax: {Kiosk} GB, ExchangePlan1Max: {Plan1} GB",
                tenantId, resolved.ResolvedFrom,
                resolved.ExchangeKioskMaxGb, resolved.ExchangePlan1MaxGb);

            return resolved;
        }

        public async Task<List<OptimizationSettings>> GetAllAsync(string scope, Guid? scopeId = null)
        {
            var q = _context.OptimizationSettings.Where(s => s.Scope == scope);
            q = scope switch
            {
                "reseller" when scopeId.HasValue => q.Where(s => s.ResellerId == scopeId),
                "tenant" when scopeId.HasValue => q.Where(s => s.TenantId == scopeId),
                _ => q
            };
            return await q.OrderByDescending(s => s.UpdatedAt).ToListAsync();
        }

        public async Task<OptimizationSettings> UpsertAsync(
            UpsertOptimizationSettingsRequest request, Guid updatedBy)
        {
            Validate(request);

            var existing = await _context.OptimizationSettings
                .FirstOrDefaultAsync(s =>
                    s.Scope == request.Scope &&
                    s.ResellerId == request.ResellerId &&
                    s.TenantId == request.TenantId);

            if (existing is null)
            {
                existing = new OptimizationSettings
                {
                    Id = Guid.NewGuid(),
                    Scope = request.Scope,
                    ResellerId = request.ResellerId,
                    TenantId = request.TenantId,
                    CreatedBy = updatedBy,
                    CreatedAt = DateTimeOffset.UtcNow,
                };
                _context.OptimizationSettings.Add(existing);
            }

            if (request.ExchangeKioskMaxGb.HasValue) existing.ExchangeKioskMaxGb = request.ExchangeKioskMaxGb;
            if (request.ExchangePlan1MaxGb.HasValue) existing.ExchangePlan1MaxGb = request.ExchangePlan1MaxGb;
            if (request.ActiveThresholdDays.HasValue) existing.ActiveThresholdDays = request.ActiveThresholdDays;
            if (request.IdleThresholdDays.HasValue) existing.IdleThresholdDays = request.IdleThresholdDays;
            if (request.InactiveUserAction is not null) existing.InactiveUserAction = request.InactiveUserAction;
            if (request.AllowFrontlineDowngrade.HasValue) existing.AllowFrontlineDowngrade = request.AllowFrontlineDowngrade;
            if (request.MinimumTierFloor is not null) existing.MinimumTierFloor = request.MinimumTierFloor;

            existing.IsActive = true;
            existing.UpdatedBy = updatedBy;
            existing.UpdatedAt = DateTimeOffset.UtcNow;

            await _context.SaveChangesAsync();
            return existing;
        }

        public async Task DeactivateAsync(Guid id, Guid updatedBy)
        {
            var row = await _context.OptimizationSettings.FindAsync(id)
                ?? throw new KeyNotFoundException($"OptimizationSettings {id} not found.");

            if (row.Scope == "platform")
                throw new InvalidOperationException(
                    "The platform-level settings row cannot be deactivated. Edit its values instead.");

            row.IsActive = false;
            row.UpdatedBy = updatedBy;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();
        }

        private static void Validate(UpsertOptimizationSettingsRequest r)
        {
            if (r.Scope is not ("platform" or "reseller" or "tenant"))
                throw new ArgumentException("Scope must be 'platform', 'reseller', or 'tenant'.");
            if (r.Scope == "reseller" && r.ResellerId is null)
                throw new ArgumentException("ResellerId required for reseller scope.");
            if (r.Scope == "tenant" && r.TenantId is null)
                throw new ArgumentException("TenantId required for tenant scope.");
            if (r.ExchangeKioskMaxGb.HasValue && r.ExchangePlan1MaxGb.HasValue
                && r.ExchangeKioskMaxGb >= r.ExchangePlan1MaxGb)
                throw new ArgumentException("ExchangeKioskMaxGb must be less than ExchangePlan1MaxGb.");
            if (r.ActiveThresholdDays.HasValue && r.IdleThresholdDays.HasValue
                && r.ActiveThresholdDays >= r.IdleThresholdDays)
                throw new ArgumentException("ActiveThresholdDays must be less than IdleThresholdDays.");
            var validActions = new[] { "Remove", "Downgrade", "Flag" };
            if (r.InactiveUserAction is not null && !validActions.Contains(r.InactiveUserAction))
                throw new ArgumentException($"InactiveUserAction must be one of: {string.Join(", ", validActions)}.");
        }
    }
}
