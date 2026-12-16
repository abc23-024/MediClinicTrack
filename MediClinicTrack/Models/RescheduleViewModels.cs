using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models;

// Task A4: the page where a receptionist moves a scheduled appointment to a free slot.
public class RescheduleViewModel
{
    // The appointment being moved.
    public int AppointmentId { get; init; }
    public string PatientName { get; init; } = string.Empty;
    public string CurrentPractitionerName { get; init; } = string.Empty;
    public string FacilityName { get; init; } = string.Empty;
    public DateTime StartTime { get; init; }
    public DateTime EndTime { get; init; }
    public string StatusLabel { get; init; } = string.Empty;

    // Null when the appointment can be moved; otherwise why not, in plain words.
    public string? RefusedReason { get; init; }
    public bool CanReschedule => RefusedReason is null;

    // Active practitioners at the original practitioner's facility only.
    public List<SelectListItem> Practitioners { get; set; } = new();
    public int? PractitionerId { get; set; }
    public string? PractitionerName { get; set; }
    public DateOnly Date { get; set; }

    // Free slots for the chosen practitioner and day.
    public List<ConfirmSlotOption> Slots { get; set; } = new();

    public string? Notice { get; set; }
    public string? ErrorMessage { get; set; }
}

public enum RescheduleOutcomeKind { Rescheduled, NotFound, Refused, Failed, ChangedByOther }

// NewDate is the clinic day of the new appointment (the schedule opens on it after success).
public record RescheduleOutcome(
    RescheduleOutcomeKind Kind,
    string Message,
    int? NewAppointmentId = null,
    DateOnly? NewDate = null);
