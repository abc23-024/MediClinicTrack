namespace MediClinicTrack.Models;

// View models for the three staff dashboards. Built by StaffDashboardService.

public class ReceptionDashboardViewModel
{
    public int TotalPatients { get; init; }
    public int RegisteredToday { get; init; }
    public int RegisteredLast7Days { get; init; }
    public IReadOnlyList<RecentPatientRow> RecentPatients { get; init; } = [];

    // Task C3: follow-ups waiting to be booked, and how many of them are past their due-by date.
    public int OpenFollowUps { get; init; }
    public int OverdueFollowUps { get; init; }
}

// IdNumberMasked shows only the last 4 characters, e.g. "•••• 1234".
public record RecentPatientRow(string FullName, string IdType, string IdNumberMasked, DateOnly DateOfBirth, DateTime RegisteredAt);

public class ClinicianDashboardViewModel
{
    public DateOnly Today { get; init; }
    public int ActivePatients { get; init; }

    // Task B2: "My day", filled in by ClinicianDayService.
    public ClinicianDayViewModel Day { get; set; } = new();

    // Task C2: the clinician's own Open and Booked follow-ups, overdue first.
    public IReadOnlyList<ClinicianFollowUpRow> FollowUps { get; set; } = [];
}

// Manager sees totals only: no patient names or ID numbers.
public class ManagerDashboardViewModel
{
    public int TotalPatients { get; init; }
    public int NewPatientsThisMonth { get; init; }
    public int ActiveStaff { get; init; }
    public int DeactivatedPatientAccounts { get; init; }
    public IReadOnlyList<RoleCount> StaffByRole { get; init; } = [];
    public IReadOnlyList<MonthCount> RegistrationsByMonth { get; init; } = [];

    // Task D2: appointment report for one facility and clinic date range.
    public ManagerReportSectionViewModel Report { get; set; } = new();
}

public record MonthCount(string Month, int Count);
