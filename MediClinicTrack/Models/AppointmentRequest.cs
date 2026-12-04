using System;
using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public class AppointmentRequest
    {
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        public string TrackingReference { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string Status { get; set; } = "Pending Review";

        [Required]
        [StringLength(150)]
        public string Facility { get; set; } = string.Empty;

        [DataType(DataType.Date)]
        public DateOnly TargetDate { get; set; }

        [Required]
        [StringLength(500)]
        public string Symptoms { get; set; } = string.Empty;

        // Foreign key to Patient
        public int PatientId { get; set; }
        public Patient Patient { get; set; } = null!;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
