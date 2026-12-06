using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models
{
    // What the patient types on /AppointmentRequests/Create. Original by Munashe (PR #23).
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

        // Filled by the controller, never read from the posted form.
        [BindNever]
        public List<SelectListItem> Facilities { get; set; } = new();

        // Earliest and latest dates the form accepts (shown as min/max on the date box).
        [BindNever]
        public DateOnly EarliestDate { get; set; }
        [BindNever]
        public DateOnly LatestDate { get; set; }
    }
}
