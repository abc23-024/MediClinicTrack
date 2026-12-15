namespace MediClinicTrack.Models
{
    // The only values FollowUp.Status may hold. The database has a matching
    // CHECK constraint (CK_FollowUps_Status), so keep the two lists in step.
    public static class FollowUpStatuses
    {
        public const string Open = "Open";       // requested by the clinician, not booked yet
        public const string Booked = "Booked";   // reception booked an appointment for it (task C3)
        public const string Closed = "Closed";   // no longer needed

        public static bool IsValid(string status)
        {
            return status == Open ||
                   status == Booked ||
                   status == Closed;
        }
    }
}
