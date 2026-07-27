using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ── Read-only mirror of lpcs_auth.resellers ───────────────────────────────────
    // Registered with ExcludeFromMigrations() — owned by AuthService.
    // LicenseService reads this for reseller count and display names.
    [Table("resellers")]
    public class ResellerMirror
    {
        [Key][Column("reseller_id")] public Guid ResellerId { get; set; }
        [MaxLength(255)][Column("reseller_name")] public string ResellerName { get; set; } = null!;
        [MaxLength(255)][Column("company_name")] public string? CompanyName { get; set; }
        [MaxLength(255)][Column("contact_email")] public string? ContactEmail { get; set; }
        [Column("is_active")] public bool IsActive { get; set; }
        [Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
    }
}
