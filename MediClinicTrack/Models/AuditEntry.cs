
using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;

namespace MediClinicTrack.Models;

// One row in the audit log: who changed which account, what, and when.
// Rows are only ever added, never changed or deleted.
// Never store passwords, set-password links, ID numbers or phone numbers in Summary.
public class AuditEntry
{
    public int Id { get; set; }

    // Always UTC. Shown in local time on the page.
    public DateTime OccurredAt { get; set; }

    // The Admin who made the change. Accounts are never deleted, so this always points somewhere.
    [Required]
    public string ActorUserId { get; set; } = string.Empty;
    public ApplicationUser ActorUser { get; set; } = null!;

    public AuditAction Action { get; set; }

    // The account that was changed.
    public string? TargetUserId { get; set; }
    public ApplicationUser? TargetUser { get; set; }

    // Plain-words description, e.g. "Role: Clinician → Manager".
    [Required]
    [StringLength(500)]
    public string Summary { get; set; } = string.Empty;
}

// Stored as text in the database (e.g. "RoleChanged"), so the table is readable on its own.
public enum AuditAction
{
    AccountCreated,
    DetailsEdited,
    RoleChanged,
    Deactivated,
    Reactivated,
    SetPasswordLinkMade,
    ScheduleViewed,
    TriageViewed,
    AppointmentConfirmed,
    // New values go at the END (stored as text, but keep the order stable anyway).
    ClinicianLinked,
    ClinicianUnlinked,
    ClinicianDayViewed,
    AppointmentOutcomeRecorded,
    RequestDeclined, // Task A1: reception declines a request
    RequestCancelled,
    FollowUpRequested, // Task C2: clinician asks reception to book a follow-up
    FollowUpsViewed,   // Task C3: reception opens the open follow-ups list
    FollowUpBooked,    // Task C3: reception books an appointment for a follow-up
    ConfirmViewed,     // Task E3: reception opens the confirm page (shows reason for visit)
    AppointmentCancelled, // Task A3: reception cancels an appointment
    ManagerReportViewed,
    AppointmentRescheduled, // Task A4: reception moves an appointment to another slot
    RescheduleViewed,  // Task A4: reception opens the reschedule page (shows the patient's appointment)
    PatientSearched,   // Reception searches for a patient (summary holds the count only)
    RequestCreatedForPatient, // Reception creates a request for a patient who phoned or walked in
    BookForPatientViewed,     // Reception opens the book-for-patient form (shows name and date of birth)
    ManagerReportExported     // A manager downloads a report as CSV (totals only; summary holds ids and dates)
}
