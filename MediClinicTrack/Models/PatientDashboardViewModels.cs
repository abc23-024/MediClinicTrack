namespace MediClinicTrack.Models
{
    // US05 (5.4): the patient's own dashboard at /Patient. Only what the page shows:
    // no database ids, no ID numbers, nothing about other patients.
    public class PatientDashboardViewModel
    {
        // The name on the linked Patient record; null when the account has no Patient record.
        public string? PatientName { get; init; }
        public bool HasPatientRecord => PatientName is not null;

        // Today in clinic time (Botswana), shown in the header.
        public DateOnly Today { get; init; }

        // Scheduled appointments from now onwards, soonest first.
        public IReadOnlyList<UpcomingAppointmentRow> Upcoming { get; init; } = Array.Empty<UpcomingAppointmentRow>();

        // The newest few requests, newest first.
        public IReadOnlyList<RecentRequestRow> RecentRequests { get; init; } = Array.Empty<RecentRequestRow>();
    }

    // StartTime and EndTime are clinic time (that is how appointments are stored).
    public record UpcomingAppointmentRow(
        DateTime StartTime,
        DateTime EndTime,
        string PractitionerName,
        string FacilityName);

    // StatusLabel is the patient-friendly wording ("Pending review" instead of "Pending").
    public record RecentRequestRow(
        string TrackingReference,
        string FacilityName,
        DateOnly TargetDate,
        string StatusLabel);
}
