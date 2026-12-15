namespace MediClinicTrack.Models
{
    public class Appointment
    {
        public int Id { get; set; }

        public int PatientId { get; set; }
        public Patient Patient { get; set; } = null!;

        public int PractitionerId { get; set; }
        public Practitioner Practitioner { get; set; } = null!;

        // Appointment times are stored in Botswana clinic
        // local time (UTC+2).
        public DateTime StartTime { get; set; }

        public DateTime EndTime { get; set; }

        // Audit timestamps are stored in UTC.
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public string Status { get; set; } = AppointmentStatuses.Scheduled;
        
        // Database-generated value used to enforce unique
        // bookings while allowing cancelled appointments.
        public DateTime? OccupiedStartTime { get; private set; }

        // Task B2: the request this appointment was confirmed from, so the clinician can read
        // the reason for visit through it (the reason stays encrypted on the request, never
        // copied). Null for appointments booked before this link existed and for appointments
        // cancelled by a confirm race. Unique: one request gives at most one appointment.
        public int? AppointmentRequestId { get; set; }
        public AppointmentRequest? AppointmentRequest { get; set; }

        // A3: Fixed administrative cancellation reason.
        public string? CancellationReason { get; set; }
    }
}
