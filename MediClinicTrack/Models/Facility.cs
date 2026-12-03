using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public class Facility
    {
        public int Id { get; set; }

        [Required]
        public string Name { get; set; } = string.Empty;

        public string Location { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
    }
}
