namespace MediClinicTrack.Models
{
    // One row on "My requests". Only what the page shows: no ids, no patient details.
    public record AppointmentRequestListItem(
        string TrackingReference,
        string FacilityName,
        DateOnly TargetDate,
        string Status,
        DateTime CreatedAt);

    // The "Request submitted" page.
    public record AppointmentRequestSubmittedViewModel(
        string TrackingReference,
        string FacilityName,
        DateOnly TargetDate,
        string Status);
}
