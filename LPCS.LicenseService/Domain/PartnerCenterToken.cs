using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PARTNER CENTER TOKEN — stores the OAuth2 refresh token from the consent flow.
    // Only one row ever exists (singleton table).
    // The refresh token is rotated on every use — never stale in theory,
    // but can be revoked if the Admin Agent account password changes or MFA lapses.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("partner_center_tokens")]
    public class PartnerCenterToken
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The OAuth2 refresh token issued by AAD during the consent flow.
        /// Rotated on every use. Empty string = consent has been revoked/expired.
        /// </summary>
        [Required]
        [Column("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;

        [Required]
        [Column("created_at", TypeName = "timestamptz")]
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

        [Required]
        [Column("updated_at", TypeName = "timestamptz")]
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    }
}
