using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_teams_activity")]
    public class UserTeamsActivity
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }
        [Column("user_principal_name")] public string? UserPrincipalName { get; set; }
        [Column("team_chat_message_count")] public long? TeamChatMessageCount { get; set; }
        [Column("private_chat_message_count")] public long? PrivateChatMessageCount { get; set; }
        [Column("call_count")] public long? CallCount { get; set; }
        [Column("meeting_count")] public long? MeetingCount { get; set; }
        [Column("is_licensed")] public bool IsLicensed { get; set; }
        [Column("last_activity_date")] public DateOnly? LastActivityDate { get; set; }
        [Column("report_date")] public DateOnly ReportDate { get; set; }
        [Column("report_period")] public int ReportPeriod { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }
}
