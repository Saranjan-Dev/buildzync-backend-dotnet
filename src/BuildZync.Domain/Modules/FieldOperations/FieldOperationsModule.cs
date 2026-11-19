namespace BuildZync.Domain.Modules.FieldOperations;

/// <summary>
/// Workforce, attendance, daily reports and site evidence (M5).
/// M5-01: <see cref="DailySiteReportService"/> / <see cref="AttendanceService"/> (Auth-independent; workers have no login).
/// M5-02: <see cref="Media.EvidenceMediaService"/> / <see cref="Media.PrivateObjectAccessPolicy"/>.
/// M5-03: <see cref="DailyReportReviewService"/> (Reviewed ≠ Published; version conflict).
/// </summary>
public static class FieldOperationsModule
{
    public const string Name = "FieldOperations";
    public const string OwnerDeveloper = "Dev2";
}
