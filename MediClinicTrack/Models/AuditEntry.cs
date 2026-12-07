namespace MediClinicTrack.Models;

public enum AuditAction
{
    AccountCreated,
    DetailsEdited,
    RoleChanged,
    Deactivated,
    Reactivated,
    SetPasswordLinkMade,

    // My action:
    AppointmentConfirmed,

    // Ditiro tsa lona:
    ScheduleViewed,
    TriageViewed
}
