using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models
{
    // US05 tasks 5.2/5.3: the page where a receptionist turns a request into an appointment.

    // One free slot, shown as a button. Times are clinic local time.
    public record ConfirmSlotOption(DateTime StartTime, DateTime EndTime)
    {
        // Sent back in the form, e.g. "2026-12-10T09:20". No time zone on purpose.
        public string Value => StartTime.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    public class ConfirmRequestViewModel
    {
        public int RequestId { get; init; }
        public string TrackingReference { get; init; } = string.Empty;
        public string PatientName { get; init; } = string.Empty;

        public string PatientApplicationUserId { get; set; } = string.Empty;
        public string FacilityName { get; init; } = string.Empty;
        public DateOnly TargetDate { get; init; }
        public string Reason { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public bool IsPending => Status == AppointmentRequestStatuses.Pending;

        // Active practitioners at the request's facility only.
        public List<SelectListItem> Practitioners { get; set; } = new();
        public int? PractitionerId { get; set; }
        public string? PractitionerName { get; set; }
        public DateOnly Date { get; set; }

        // Free slots for the chosen practitioner and date (empty until both are chosen).
        public List<ConfirmSlotOption> Slots { get; set; } = new();

        public string? Notice { get; set; }
        public string? ErrorMessage { get; set; }

        // Task A1: shown next to the decline reason dropdown.
        public string? DeclineError { get; set; }
    }

    public enum ConfirmOutcomeKind { Confirmed, NotFound, AlreadyHandled, Failed, ConfirmedByOther }

    public record ConfirmOutcome(ConfirmOutcomeKind Kind, string Message, int? AppointmentId = null);

    // Task A1: the result of declining a request.
    public enum DeclineOutcomeKind { Declined, NotFound, AlreadyHandled, InvalidReason, ChangedByOther }

    public record DeclineOutcome(DeclineOutcomeKind Kind, string Message);
}
