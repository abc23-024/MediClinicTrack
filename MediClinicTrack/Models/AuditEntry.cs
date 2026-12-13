using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;

namespace MediClinicTrack.Models;

public class AuditEntry
{
    public int Id { get; set; }

    public DateTime OccurredAt { get; set; }

    [Required]
    public string ActorUserId { get; set; } = string.Empty;
    public ApplicationUser ActorUser { get; set; } = null!;

    public AuditAction Action { get; set; }

    public string? TargetUserId { get; set; }
    public ApplicationUser? TargetUser { get; set; }

    [Required]
    [StringLength(500)]
    public string Summary { get; set; } = string.Empty;
}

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
    AppointmentCancelled
}
