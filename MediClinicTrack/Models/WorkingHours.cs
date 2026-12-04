using System;
using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    public class WorkingHours
    {
        public int Id { get; set; }

        public int PractitionerId { get; set; }
        public Practitioner? Practitioner { get; set; }

        // DayOfWeek Enum (0 = Sunday, 1 = Monday, etc.)
        public DayOfWeek DayOfWeek { get; set; }
        
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        
        // Slot length in minutes (e.g., 20)
        public int SlotLengthMinutes { get; set; } = 20;
    }
}
