namespace MediClinicTrack.Models;

// Task C2: what FollowUpService.RequestAsync did.
public enum FollowUpRequestKind { Requested, NotFound, Refused, Invalid }

// Refused: a message for the whole appointment (wrong status, already requested).
// Invalid: errors to show next to the due-by and note fields.
public record FollowUpRequestResult(
    FollowUpRequestKind Kind,
    string Message,
    string? DueByError = null,
    string? NoteError = null)
{
    public static FollowUpRequestResult NotFound() => new(FollowUpRequestKind.NotFound, "That appointment was not found.");
    public static FollowUpRequestResult Refused(string message) => new(FollowUpRequestKind.Refused, message);
    public static FollowUpRequestResult Invalid(string? dueByError, string? noteError) =>
        new(FollowUpRequestKind.Invalid, "Check the follow-up details.", dueByError, noteError);
}

// The request form sent back with what was typed and the errors, after an invalid POST.
public class FollowUpFormState
{
    public int AppointmentId { get; init; }
    public string? DueBy { get; init; }
    public string? Note { get; init; }
    public string? DueByError { get; init; }
    public string? NoteError { get; init; }
}

// One row of the clinician dashboard's follow-ups panel.
public record ClinicianFollowUpRow(int Id, string PatientName, DateOnly DueBy, string Status, bool IsOverdue);

// ---- Task C3: reception books follow-ups ----

// One open follow-up on /Reception/FollowUps. Note is the clinician's note for reception.
public record ReceptionFollowUpRow(
    int Id,
    string PatientName,
    string PractitionerName,
    string FacilityName,
    DateOnly DueBy,
    bool IsOverdue,
    string? Note);

public class ReceptionFollowUpListViewModel
{
    public DateOnly Today { get; init; }

    // Overdue first, then by due-by date.
    public IReadOnlyList<ReceptionFollowUpRow> Rows { get; init; } = [];

    // Shown once after a booking.
    public string? StatusMessage { get; set; }
}

// The page where a receptionist books an appointment for a follow-up (like Confirm).
public class FollowUpBookViewModel
{
    public int FollowUpId { get; init; }
    public string PatientName { get; init; } = string.Empty;
    public string OriginalPractitionerName { get; init; } = string.Empty;
    public string FacilityName { get; init; } = string.Empty;
    public DateOnly DueBy { get; init; }
    public DateOnly Today { get; init; }
    public string? Note { get; init; }
    public string Status { get; init; } = string.Empty;
    public bool IsOpen => Status == FollowUpStatuses.Open;
    public bool IsOverdue => IsOpen && DueBy < Today;

    // Active practitioners at the original appointment's facility only.
    public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Practitioners { get; set; } = new();
    public int? PractitionerId { get; set; }
    public string? PractitionerName { get; set; }
    public DateOnly Date { get; set; }

    // Free slots for the chosen practitioner and day.
    public List<ConfirmSlotOption> Slots { get; set; } = new();

    public string? Notice { get; set; }
    public string? ErrorMessage { get; set; }
}

public enum FollowUpBookOutcomeKind { Booked, NotFound, AlreadyBooked, Failed, BookedByOther }

public record FollowUpBookOutcome(FollowUpBookOutcomeKind Kind, string Message, int? AppointmentId = null);
