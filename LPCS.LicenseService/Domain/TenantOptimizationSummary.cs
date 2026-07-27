using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // TENANT OPTIMIZATION SUMMARY
    // Aggregated per tenant — total savings potential, breakdown by type,
    // computed after each optimization run.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("tenant_optimization_summaries")]
    [Index(nameof(TenantId), IsUnique = true, Name = "idx_tos_tenant")]
    public class TenantOptimizationSummary
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][Column("tenant_id")] public Guid TenantId { get; set; }

        [Column("total_users_analyzed")] public int TotalUsersAnalyzed { get; set; }
        [Column("users_with_savings")] public int UsersWithSavings { get; set; }
        [Column("inactive_users")] public int InactiveUsers { get; set; }
        [Column("downgrade_candidates")] public int DowngradeCandidates { get; set; }
        [Column("already_optimal")] public int AlreadyOptimal { get; set; }

        [Column("total_monthly_saving", TypeName = "numeric(18,4)")] public decimal TotalMonthlySaving { get; set; }
        [Column("total_annual_saving", TypeName = "numeric(18,4)")] public decimal TotalAnnualSaving { get; set; }
        [Column("current_monthly_spend", TypeName = "numeric(18,4)")] public decimal CurrentMonthlySpend { get; set; }
        [Column("saving_percent", TypeName = "numeric(5,2)")] public decimal SavingPercent { get; set; }

        [Required][Column("computed_at")] public DateTimeOffset ComputedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    }
}
