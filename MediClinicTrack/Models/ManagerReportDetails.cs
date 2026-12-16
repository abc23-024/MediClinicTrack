namespace MediClinicTrack.Models;

// The nine report tiles on the manager dashboard, as they appear in the drill-through URL.
public static class ManagerReportTypes
{
    public const string Appointments = "appointments";
    public const string Attended = "attended";
    public const string DidNotAttend = "did-not-attend";
    public const string Cancelled = "cancelled";
    public const string NoShowRate = "no-show-rate";
    public const string PendingRequests = "pending-requests";
    public const string OldestWait = "oldest-wait";
    public const string OpenFollowUps = "open-follow-ups";
    public const string OverdueFollowUps = "overdue-follow-ups";
}

// One list page. Headers and rows are plain text so the same view shows every list.
public class ReportDetailsViewModel
{
    // Set when the link was not valid. Nothing else is filled in then.
    public string? Error { get; init; }

    public string ReportType { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? SummaryNote { get; init; }

    public int FacilityId { get; init; }
    public string FacilityName { get; init; } = string.Empty;
    public string FromText { get; init; } = string.Empty;   // yyyy-MM-dd
    public string ToText { get; init; } = string.Empty;     // yyyy-MM-dd
    public string RangeText { get; init; } = string.Empty;  // "12 Dec to 14 Dec 2026"

    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageCount { get; init; } = 1;

    public IReadOnlyList<string> Headers { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
}