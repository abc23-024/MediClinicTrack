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
}

// One appointment. Reason is null when the appointment has no linked request ("Not recorded").
public record ClinicianDayRow(
    int Id,
    DateTime StartTime,
    DateTime EndTime,
    string PatientName,
    string Status,
    string? Reason)
{
    public string StatusLabel => AppointmentStatuses.Label(Status);
}
