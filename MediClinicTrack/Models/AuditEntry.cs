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

    // The Admin who made the change. Accounts are never deleted.
    [Required]
    public string ActorUserId { get; set; } = string.Empty;
    public ApplicationUser ActorUser { get; set; } = null!;

    public AuditAction Action { get; set; }

    // The account that was changed.
    public string? TargetUserId { get; set; }
    public ApplicationUser? TargetUser { get; set; }

    // Plain-words description.
    [Required]
    [StringLength(500)]
    public string Summary { get; set; } = string.Empty;
}

// Stored as text in the database.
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

    // New values go at the END.
    ClinicianLinked,
    ClinicianUnlinked,
    ClinicianDayViewed,
    AppointmentOutcomeRecorded,
    RequestDeclined,
    RequestCancelled,
    FollowUpRequested,
    FollowUpsViewed,
    FollowUpBooked,

    // Task A3: reception cancels a confirmed appointment.
    AppointmentCancelled
}