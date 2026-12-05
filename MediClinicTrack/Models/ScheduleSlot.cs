namespace MediClinicTrack.Models;

public enum SlotStatus
{
    Free,
    Booked,
    Unavailable
}

public record ScheduleSlot(
    int PractitionerId,
    int FacilityId,
    DateTime StartTime,
    DateTime EndTime,
    SlotStatus Status,
    int? AppointmentId);
