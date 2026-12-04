using System;

namespace MediClinicTrack.Models
{
    public class WorkingHours
    {
        public int Id { get; set; }

        public int PractitionerId { get; set; }
        public Practitioner? Practitioner { get; set; }

        public DayOfWeek DayOfWeek { get; set; }

        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }

        public int SlotLengthMinutes { get; set; } = 20;
    }
}
