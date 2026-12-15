namespace MediClinicTrack.Models
{
    public static class DeclineReasons
    {
        public const string NoSuitableSlot = "No suitable slot";
        public const string WrongFacility = "Wrong facility";
        public const string NeedsUrgentCare = "Needs urgent care elsewhere";
        public const string DuplicateRequest = "Duplicate request";
        public const string Other = "Other";

        public static readonly List<string> All = new()
        {
            NoSuitableSlot, WrongFacility, NeedsUrgentCare, DuplicateRequest, Other
        };
    }
}