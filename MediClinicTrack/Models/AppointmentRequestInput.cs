using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models
{
    public class AppointmentRequestInput
    {
        [Required(ErrorMessage = "Please choose a facility.")]
        [Display(Name = "Facility")]
        public int? FacilityId { get; set; }

        [Required(ErrorMessage = "Please choose a date.")]
        [DataType(DataType.Date)]
        [Display(Name = "Preferred date")]
        public DateOnly? TargetDate { get; set; }

        [Required(ErrorMessage = "Please tell us the reason for your visit.")]
        [StringLength(500, ErrorMessage = "The reason must be 500 characters or fewer.")]
        [Display(Name = "Reason for visit")]
        public string Reason { get; set; } = string.Empty;

        public List<SelectListItem> Facilities { get; set; } = new();
    }
}