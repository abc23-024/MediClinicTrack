namespace MediClinicTrack.Models
{
    public sealed class CancelAppointmentViewModel
    {
        public CancelAppointmentInput Input { get; set; } = new();

        public DateTime StartTime { get; set; }

        public DateTime EndTime { get; set; }

        public string Status { get; set; } = string.Empty;
    }
}