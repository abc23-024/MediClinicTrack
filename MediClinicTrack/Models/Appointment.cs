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

        // A3: Link a confirmed appointment to its originating request.
        public int? AppointmentRequestId { get; set; }

        public AppointmentRequest? AppointmentRequest { get; set; }

        // A3: Retain the reason when reception cancels an appointment.
        public string? CancellationReason { get; set; }
    }
}
