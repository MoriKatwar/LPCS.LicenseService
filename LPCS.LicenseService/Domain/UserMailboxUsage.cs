using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_mailbox_usage")]
    public class UserMailboxUsage
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }
        [Column("mailbox_size_gb")] public decimal? MailboxSizeGb { get; set; }
        [Column("last_activity_date")] public DateOnly? LastActivityDate { get; set; }
        [Column("has_archive")] public bool? HasArchive { get; set; }  // Exchange archive mailbox enabled
        [MaxLength(50)][Column("recipient_type")] public string? RecipientType { get; set; }  // "User" | "SharedMailbox" | "RoomMailbox" etc.

        // ExchangeOnline plan — computed from byte thresholds (reference logic):
        //   > 52,613,349,376 bytes → Plan 2
        //   < 1,931,174,912 bytes  → Kiosk  (+ Archiving if HasArchive)
        //   else                   → Plan 1  (+ Archiving if HasArchive)
        //   SharedMailbox          → None (Shared) or Archiving
        // Appended with " Inactive" when LastActivityDate > LongIdleDays old.
        [MaxLength(50)][Column("required_exchange_plan")] public string? RequiredExchangePlan { get; set; }
        [MaxLength(50)][Column("exchange_online_plan")] public string? ExchangeOnlinePlan { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }

}
