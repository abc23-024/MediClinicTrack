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
