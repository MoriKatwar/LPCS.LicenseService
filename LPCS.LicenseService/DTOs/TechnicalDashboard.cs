namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — Technical Dashboard
    // ══════════════════════════════════════════════════════════════════════════════

    public record TechnicalDashboard(
        Guid TenantId,
        DateTimeOffset? LastSyncedAt,
        UserStats Users,
        ActivityStats? Activity,     // null if optimisation engine hasn't run yet
        ProductUsageStats ProductUsage,
        MailboxStats Mailbox,
        TeamsStats Teams,
        OneDriveStats OneDrive,
        AppUsageStats AppUsage
    );

    public record UserStats(
        int Total,
        int Active,
        int Disabled,
        int Licensed,
        int Unlicensed
    );

    public record ActivityStats(
        // Active  = Active + New (newly onboarded)
        int Active,
        int Idle,
        int LongIdle,           // last sign-in ≤ LongIdleThresholdDays (default 180)
                                // Inactive = Inactive + Blocked
        int Inactive,
        decimal ActivePercent,
        decimal IdlePercent,
        decimal LongIdlePercent,
        decimal InactivePercent
    );

    public record ProductUsageStats(
        int UsersWithExchange,
        int UsersWithTeams,
        int UsersWithOneDrive,
        int UsersWithSharePoint,
        int UsersWithDesktopOffice
    );

    public record MailboxStats(
        int TotalMailboxes,
        decimal TotalSizeGb,
        decimal AverageSizeGb,
        int KioskPlanCount,   // mailbox < 2 GB
        int Plan1Count,       // 2–50 GB
        int Plan2Count        // > 50 GB
    );

    public record TeamsStats(
        int LicensedUsers,
        int ActiveLast30Days,
        long TotalMessages,
        long TotalCalls,
        long TotalMeetings,
        int WebUsers,
        int MobileUsers
    );

    public record OneDriveStats(
        int TotalUsers,
        decimal TotalUsedGb,
        decimal TotalAllocatedGb,
        decimal StorageUtilisationPercent
    );

    public record AppUsageStats(
        int DesktopOfficeUsers,
        int WebOfficeUsers,
        int MobileOfficeUsers
    );
}
