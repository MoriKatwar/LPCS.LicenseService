using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Domain
{
    // ── PRICE LIST ────────────────────────────────────────────────────────────────
    // One row per import run from Partner Center:
    //   GET https://api.partnercenter.microsoft.com/v1/catalogs/azure?country={cc}
    // or the license price sheet endpoint.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("price_lists")]
    [Index(nameof(EffectiveDate), Name = "idx_pl_effective_date")]
    [Index(nameof(IsActive), Name = "idx_pl_active")]
    public class PriceList
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; }

        /// <summary>e.g. "2024-01" — year-month of the Partner Center price sheet.</summary>
        [Required]
        [MaxLength(20)]
        [Column("period")]
        public string Period { get; set; } = null!;

        /// <summary>ISO 3166-1 alpha-2 country code the price sheet applies to — e.g. "US", "GB", "NL".</summary>
        [Required]
        [MaxLength(5)]
        [Column("country_code")]
        public string CountryCode { get; set; } = null!;

        /// <summary>ISO 4217 currency code — e.g. "USD", "GBP", "EUR".</summary>
        [Required]
        [MaxLength(5)]
        [Column("currency_code")]
        public string CurrencyCode { get; set; } = null!;

        /// <summary>Date from which this price list is the active baseline.</summary>
        [Required]
        [Column("effective_date")]
        public DateOnly EffectiveDate { get; set; }

        /// <summary>True = this is the current active base price list. Only one active per country/currency.</summary>
        [Required]
        [Column("is_active")]
        public bool IsActive { get; set; } = true;

        /// <summary>Raw JSON response from Partner Center — stored for audit / reprocessing.</summary>
        [Column("raw_json", TypeName = "jsonb")]
        public string? RawJson { get; set; }

        [Required]
        [Column("imported_by")]
        public Guid ImportedBy { get; set; }                // super_admin user who triggered the import

        [Required]
        [Column("imported_at")]
        public DateTimeOffset ImportedAt { get; set; }

        [Required]
        [Column("created_at")]
        public DateTimeOffset CreatedAt { get; set; }

        [Required]
        [Column("updated_at")]
        public DateTimeOffset UpdatedAt { get; set; }

        public ICollection<PriceListItem> Items { get; set; } = new List<PriceListItem>();
    }
}
