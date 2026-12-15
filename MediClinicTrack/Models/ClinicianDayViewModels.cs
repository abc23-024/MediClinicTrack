namespace MediClinicTrack.Models;

// Task B2: the signed-in clinician's appointments for one day (clinic local time).
public class ClinicianDayViewModel
{
    public DateOnly Date { get; init; }
    public DateOnly Today { get; init; }

    // False when no practitioner is linked to the signed-in account: the page shows a
    // plain message instead of a list.
    public bool IsLinked { get; init; }
    public string PractitionerName { get; init; } = string.Empty;

    // Earliest first; cancelled appointments after all the others.
    public IReadOnlyList<ClinicianDayRow> Appointments { get; init; } = [];

    // Task B3: shown once after recording an outcome (or when it was refused).
    public string? StatusMessage { get; set; }

    // Task C2: set only after an invalid follow-up request, to show what was typed and the
    // errors next to the fields of that appointment's form.
    public FollowUpFormState? FollowUpForm { get; set; }
}

// One appointment. Reason is null when the appointment has no linked request ("Not recorded").
public record ClinicianDayRow(
    int Id,
    DateTime StartTime,
    DateTime EndTime,
    string PatientName,
    string Status,
    string? Reason,
    bool CanRecordOutcome = false,
    DateOnly? FollowUpDueBy = null)
{
    public string StatusLabel => AppointmentStatuses.Label(Status);

    // Task C2: an attended appointment with no follow-up yet gets the request form.
    public bool CanRequestFollowUp => Status == AppointmentStatuses.Completed && FollowUpDueBy is null;
}

// Task B3: what RecordOutcomeAsync did.
public enum OutcomeResultKind { Recorded, NotFound, Refused }

public record OutcomeResult(OutcomeResultKind Kind, string Message);
