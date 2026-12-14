namespace MediClinicTrack.Models
{
    // One row on "My requests". Only what the page shows: no ids, no patient details.
    public record AppointmentRequestListItem(
        string TrackingReference,
        string FacilityName,
        DateOnly TargetDate,
        string Status,
        DateTime CreatedAt,
        string? DeclineReason = null);   // Task A1: one of DeclineReasons, set only when Declined

    // The "Request submitted" page.
    public record AppointmentRequestSubmittedViewModel(
        string TrackingReference,
        string FacilityName,
        DateOnly TargetDate,
        string Status);
}
