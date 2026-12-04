using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public class Facility
    {
        public int Id { get; set; }

        [Required]
        [StringLength(200)]
        public string Name { get; set; } = string.Empty;

        [StringLength(200)]
        public string Location { get; set; } = string.Empty;

        public bool IsActive { get; set; } = true;
    }
}
