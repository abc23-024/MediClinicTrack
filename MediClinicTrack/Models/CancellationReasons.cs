namespace MediClinicTrack.Models;

public static class CancellationReasons
{
    public const string PatientRequested = "Patient requested cancellation";
    public const string PractitionerUnavailable = "Practitioner unavailable";
    public const string FacilityUnavailable = "Facility unavailable";
    public const string SchedulingConflict = "Scheduling conflict";
    public const string DuplicateAppointment = "Duplicate appointment";
    public const string Administrative = "Administrative cancellation";
    
    // Internal reason assigned only by a successful reschedule.
    public const string Rescheduled = "Appointment rescheduled";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
    {
        PatientRequested, PractitionerUnavailable, FacilityUnavailable,
        SchedulingConflict, DuplicateAppointment, Administrative
    });
}
