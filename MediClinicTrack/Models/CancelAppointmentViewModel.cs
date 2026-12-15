using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace MediClinicTrack.Models
{
    public sealed class CancelAppointmentViewModel
    {
        public CancelAppointmentInput Input { get; set; } = new();

        [BindNever, ValidateNever]
        public DateTime StartTime { get; set; }

        [BindNever, ValidateNever]
        public DateTime EndTime { get; set; }

        [BindNever, ValidateNever]
        public string Status { get; set; } = string.Empty;
    }
}