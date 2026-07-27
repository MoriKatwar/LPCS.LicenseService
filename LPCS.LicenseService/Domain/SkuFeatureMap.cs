using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Xml.Linq;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // SKU FEATURE MAP — per-plan feature flags from m365maps.com
    // Owned by LicenseService. Used by FeatureMapper to determine minimum tier.
    // Source: https://m365maps.com/matrix.htm (Aaron Dinnage, January 2026)
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("sku_feature_map")]
    [Index(nameof(SkuId), IsUnique = true, Name = "uidx_sfm_sku_id")]
    [Index(nameof(Tier), Name = "idx_sfm_tier")]
    public class SkuFeatureMap
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][MaxLength(100)][Column("sku_id")] public string SkuId { get; set; } = null!;
        [Required][MaxLength(512)][Column("product_name")] public string ProductName { get; set; } = null!;
        [Required][MaxLength(50)][Column("tier")] public string Tier { get; set; } = null!;

        // Exchange
        [MaxLength(20)][Column("exchange_plan")] public string? ExchangePlan { get; set; }
        [Column("exchange_archiving_gb")] public int? ExchangeArchivingGb { get; set; }

        // Office Apps
        [Column("includes_desktop_office")] public bool IncludesDesktopOffice { get; set; }
        [Column("includes_web_office")] public bool IncludesWebOffice { get; set; }

        // Collaboration
        [Column("includes_teams")] public bool IncludesTeams { get; set; }
        [Column("includes_sharepoint")] public bool IncludesSharePoint { get; set; }
        [Column("onedrive_storage_gb")] public int? OneDriveStorageGb { get; set; }

        // Security
        [Column("includes_intune")] public bool IncludesIntune { get; set; }
        [Column("includes_entra_p1")] public bool IncludesEntraP1 { get; set; }
        [Column("includes_entra_p2")] public bool IncludesEntraP2 { get; set; }
        [Column("includes_defender_p1")] public bool IncludesDefenderP1 { get; set; }
        [Column("includes_defender_p2")] public bool IncludesDefenderP2 { get; set; }
        [Column("includes_defender_endpoint")] public bool IncludesDefenderEndpoint { get; set; }
        [Column("includes_dlp")] public bool IncludesDlp { get; set; }

        // Compliance
        [Column("includes_purview_basic")] public bool IncludesPurviewBasic { get; set; }
        [Column("includes_purview_premium")] public bool IncludesPurviewPremium { get; set; }
        [Column("includes_information_protection")] public bool IncludesInfoProtection { get; set; }

        // Metadata
        [MaxLength(512)][Column("source_url")] public string? SourceUrl { get; set; }
        [Column("source_date")] public DateOnly? SourceDate { get; set; }
        [Column("is_active")] public bool IsActive { get; set; } = true;
        [Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    }
}
