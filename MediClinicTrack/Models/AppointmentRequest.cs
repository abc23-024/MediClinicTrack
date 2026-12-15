using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    // US02: a patient's request for an appointment, waiting for reception to book it.
    // Original by Munashe (PR #22); Facility is now a real link to the Facilities table.
    public class AppointmentRequest
    {
        public int Id { get; set; }

        // Example: MCT-20261204-K7P2QX. Unique, so a patient can quote it at reception.
        [Required]
        [StringLength(50)]
        public string TrackingReference { get; set; } = string.Empty;

        // One of AppointmentRequestStatuses (also enforced by a database CHECK constraint).
        [Required]
        [StringLength(20)]
        public string Status { get; set; } = AppointmentRequestStatuses.Pending;

        public int FacilityId { get; set; }
        public Facility Facility { get; set; } = null!;

        // The day the patient would like. A DATE column, so no time zone can shift it.
        [DataType(DataType.Date)]
        public DateOnly TargetDate { get; set; }

        // Reason for visit in the patient's own words (not clinical notes).
        // Encrypted in the database (task 2.4, see ApplicationDbContext), so the column is
        // longer than 500. The 500-character limit is checked on AppointmentRequestInput.
        [Required]
        public string Reason { get; set; } = string.Empty;

        // A1: The reason reception declines a request.
        [StringLength(200)]
        public string? DeclineReason { get; set; }

        public int PatientId { get; set; }
        public Patient Patient { get; set; } = null!;

        // Stored in UTC.
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
