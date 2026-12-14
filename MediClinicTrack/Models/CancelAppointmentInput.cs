using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public sealed class CancelAppointmentInput
    {
        [Range(1, int.MaxValue)]
        public int AppointmentId { get; set; }

        [Required(ErrorMessage =
            "Please provide a cancellation reason.")]
        [StringLength(200, ErrorMessage =
            "The cancellation reason cannot exceed 200 characters.")]
        [Display(Name = "Cancellation reason")]
        public string Reason { get; set; } = string.Empty;
    }
}