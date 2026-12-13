namespace MediClinicTrack.Models
{
    public static class AppointmentStatuses
    {
        public const string Scheduled = "Scheduled";
        public const string Completed = "Completed";
        public const string Missed = "Missed";
        public const string Cancelled = "Cancelled";

        // What a person reads (task B2/B3). The stored values stay as they are; only the words
        // on screen change. Use this everywhere a status is shown.
        public static string Label(string status) => status switch
        {
            Scheduled => "Scheduled",
            Completed => "Attended",
            Missed => "Did not attend",
            Cancelled => "Cancelled",
            _ => status
        };

        public static bool IsValid(string status)
        {
            return status == Scheduled ||
                   status == Completed ||
                   status == Missed ||
                   status == Cancelled;
        }
    }
}
