namespace MediClinicTrack.Models
{
    public static class AppointmentStatuses
    {
        public const string Scheduled = "Scheduled";
        public const string Completed = "Completed";
        public const string Missed = "Missed";
        public const string Cancelled = "Cancelled";

        public static bool IsValid(string status)
        {
            return status == Scheduled ||
                   status == Completed ||
                   status == Missed ||
                   status == Cancelled;
        }
    }
}
