using System.ComponentModel.DataAnnotations;
using MediClinicTrack.Data;

namespace MediClinicTrack.Models
{
    public class Practitioner
    {
        public int Id { get; set; }

        [Required]
        [StringLength(200)]
        public string FullName { get; set; } = string.Empty;

        [StringLength(100)]
        public string Specialty { get; set; } = string.Empty;

        public int FacilityId { get; set; }
        public Facility? Facility { get; set; }

        public bool IsActive { get; set; } = true;

        // Added for the relationship with ApplicationUser
        public string? ApplicationUserId { get; set; } // Nullable for now
        public ApplicationUser? ApplicationUser { get; set; }
    }
}
