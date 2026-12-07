using System;
using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;

namespace MediClinicTrack.Models
{
    public class AuditEntry
    {
        public int Id { get; set; }

        [Required]
        public string ActorUserId { get; set; } = string.Empty;
        public ApplicationUser ActorUser { get; set; } = null!;

        public string? TargetUserId { get; set; }
        public ApplicationUser? TargetUser { get; set; }

        public AuditAction Action { get; set; }

        public string Summary { get; set; } = string.Empty;

        public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
    }

    public enum AuditAction
    {
        AccountCreated,
        DetailsEdited,
        RoleChanged,
        Deactivated,
        Reactivated,
        SetPasswordLinkMade,
        AppointmentConfirmed,
        ScheduleViewed,
        TriageViewed
    }
}