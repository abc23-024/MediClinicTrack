namespace MediClinicTrack.Models
{
    public enum CellState { NotScheduled, Free, Booked, Unavailable }

    public class ScheduleCell
    {
        public static readonly ScheduleCell None = new() { State = CellState.NotScheduled };

        public CellState State { get; init; }
        public string? PatientName { get; init; }
        public string? AppointmentStatus { get; init; }

        // True when the appointment's start time has passed
        // according to the clinic clock.
        public bool HasStarted { get; init; }

        // Display status without modifying the stored status.
        public string? DisplayStatus =>
            AppointmentStatus == AppointmentStatuses.Scheduled
                && HasStarted
                    ? "Awaiting outcome"
                    : AppointmentStatus is null
                        ? null
                        : AppointmentStatuses.Label(AppointmentStatus);

        // The booked appointment (used by A3 Cancel and A4 Reschedule links), and whether
        // reception may move it (Task A4: Scheduled and not started yet).
        public int? AppointmentId { get; init; }
        public bool CanReschedule { get; init; }
    }

    public class ScheduleColumn
    {
        public int PractitionerId { get; init; }
        public string FullName { get; init; } = string.Empty;
        public string Specialty { get; init; } = string.Empty;
        public bool IsActive { get; init; }
        public Dictionary<DateTime, ScheduleCell> Cells { get; } = new();
    }

    public class FacilityScheduleViewModel
    {
        public int FacilityId { get; init; }
        public string FacilityName { get; init; } = string.Empty;
        public string Location { get; init; } = string.Empty;
        public List<ScheduleColumn> Columns { get; } = new();
        public List<DateTime> Times { get; set; } = new();
        public List<string> NotWorking { get; } = new();
    }
    
    // A2: One actual appointment record from a historical date.
    public class HistoricalAppointmentViewModel
    {
        public int AppointmentId { get; init; }

        public int FacilityId { get; init; }

        public string FacilityName { get; init; } = string.Empty;

        public int PractitionerId { get; init; }

        public string PractitionerName { get; init; } = string.Empty;

        public bool PractitionerIsActive { get; init; }

        public string PatientName { get; init; } = string.Empty;

        public DateTime StartTime { get; init; }

        public DateTime EndTime { get; init; }

        public string Status { get; init; } = string.Empty;

        // True only when reliable persisted evidence identifies
        // this appointment as the original of a reschedule.
        public bool IsRescheduled { get; init; }

        // Display labels do not change stored appointment statuses.
        public string DisplayStatus => Status switch
        {
            AppointmentStatuses.Cancelled when IsRescheduled
                => "Rescheduled",

            AppointmentStatuses.Scheduled
                => "Awaiting outcome",

            _ => AppointmentStatuses.Label(Status)
        };

        // A4: Historical appointments are read-only for receptionists.
        public bool IsReadOnly => true;

        public bool CanCancel => false;

        public bool CanReschedule => false;
    }

    public class ScheduleBoardViewModel
    {
        public DateOnly Date { get; init; }
        public DateOnly Today { get; init; }
        public DateTime GeneratedAt { get; init; }
        public List<FacilityScheduleViewModel> Facilities { get; } = new();
        public int FreeCount { get; set; }
        public int BookedCount { get; set; }
        public int UnavailableCount { get; set; }
        // A2: Historical dates use actual appointment records.
        public bool IsHistorical => Date < Today;

        public List<HistoricalAppointmentViewModel> HistoricalAppointments
        {
            get;
        } = new();

        public int HistoricalAppointmentCount =>
            HistoricalAppointments.Count;

        // Task A4: shown once after an appointment was moved to this day. Holds no patient name.
        public string? StatusMessage { get; set; }
    }
}