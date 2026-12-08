namespace MediClinicTrack.Models
{
    // The only values AppointmentRequest.Status may hold. The database has a matching
    // CHECK constraint (CK_AppointmentRequests_Status), so keep the two lists in step.
    public static class AppointmentRequestStatuses
    {
        public const string Pending = "Pending";
        public const string Confirmed = "Confirmed";
        public const string Declined = "Declined";
        public const string Cancelled = "Cancelled";

        public static bool IsValid(string status)
        {
            return status == Pending ||
                   status == Confirmed ||
                   status == Declined ||
                   status == Cancelled;
        }
    }
}
