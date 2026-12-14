using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;

namespace MediClinicTrack.Models
{
    // Task C1: a clinician asks reception to book the patient again by a date.
    // One follow-up per attended appointment at most (unique AppointmentId).
    public class FollowUp
    {
        public const int NoteMaxLength = 200;

        public int Id { get; set; }

        // The attended appointment the follow-up comes from.
        public int AppointmentId { get; set; }
        public Appointment Appointment { get; set; } = null!;

        // Book the patient on or before this day (clinic date). A DATE column, so no time zone can shift it.
        public DateOnly DueBy { get; set; }

        // Optional note for reception (not clinical). Encrypted in the database like
        // AppointmentRequest.Reason, so the column is longer than 200; the 200-character limit
        // is checked in FollowUpService. Never copy it into audit summaries or logs.
        public string? Note { get; set; }

        // One of FollowUpStatuses (also enforced by a database CHECK constraint).
        [Required]
        [StringLength(20)]
        public string Status { get; set; } = FollowUpStatuses.Open;

        // Task C3: the appointment reception booked for it. Unique: one appointment answers
        // at most one follow-up.
        public int? BookedAppointmentId { get; set; }
        public Appointment? BookedAppointment { get; set; }

        // Stored in UTC.
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // The clinician who asked for it.
        [Required]
        public string CreatedByUserId { get; set; } = string.Empty;
        public ApplicationUser CreatedByUser { get; set; } = null!;
    }
}
