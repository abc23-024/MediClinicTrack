using System;
using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public class BookingRequest
    {
        [Range(1, int.MaxValue,
            ErrorMessage = "A valid patient is required.")]
        public int PatientId { get; set; }

        [Range(1, int.MaxValue,
            ErrorMessage = "A valid practitioner is required.")]
        public int PractitionerId { get; set; }

        [Range(1, int.MaxValue,
            ErrorMessage = "A valid facility is required.")]
        public int FacilityId { get; set; }

        // A3: Originating appointment request.
        [Range(1, int.MaxValue,
            ErrorMessage = "A valid appointment request is required.")]
        public int? AppointmentRequestId { get; set; }

        // Botswana clinic local time (UTC+2).
        public DateTime StartTime { get; set; }
    }
}
