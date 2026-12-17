namespace MediClinicTrack.Models;

// B4: the reports a Manager can open. A report shows on the catalogue only once its
// IsBuilt is true, so there are no links to pages that do not exist yet.
// Whoever merges a report page changes false to true on their own line.
public record ReportCatalogueEntry(
    string Key, string Name, string Description, string Path, bool SupportsPractitioner, bool IsBuilt);

public static class ReportCatalogue
{
    public static readonly IReadOnlyList<ReportCatalogueEntry> All =
    [
        new("dashboard", "Appointments, requests and follow-ups",
            "Totals for one facility over a date range, with the list behind each number.",
            "/Manager", false, true),
        new("appointment-outcomes", "Appointment outcomes",
            "Attended, did not attend, cancelled and awaiting outcome, with the no-show rate.",
            "/Manager/Reports/AppointmentOutcomes", true, false),
        new("practitioner-performance", "Practitioner performance",
            "Patients assisted, completed consultations and no-shows for each practitioner.",
            "/Manager/Reports/PractitionerPerformance", true, false),
        new("facility-performance", "Facility performance",
            "How each facility is doing over the date range.",
            "/Manager/Reports/FacilityPerformance", false, false),
        new("follow-up-performance", "Follow-up performance",
            "Follow-ups requested, booked and overdue.",
            "/Manager/Reports/FollowUps", false, false)
    ];
}

public class ReportCatalogueViewModel
{
    public ReportFilterViewModel Filters { get; init; } = new();
    public IReadOnlyList<ReportCatalogueEntry> Entries { get; init; } = [];
}