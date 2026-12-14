using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Tasks C1-C2: a clinician asks reception to book a follow-up after an attended appointment.
// - only on the clinician's own appointments (practitioner linked to the account, task B1)
// - only when the appointment is Completed ("Attended") and has no follow-up yet
// - due-by today or later (clinic time); note optional, at most 200 characters, encrypted
// - audit summary: appointment id + due-by date only. Never the note.
public class FollowUpService
{
    public const string NotAttendedMessage = "A follow-up can only be requested for an appointment marked Attended.";
    public const string AlreadyRequestedMessage = "A follow-up has already been requested for this appointment.";
    public const string DueByMissingMessage = "Enter the date the follow-up is due by.";
    public const string DueByPastMessage = "The due-by date can't be in the past. Choose today or a later date.";
    public static readonly string NoteTooLongMessage = $"The note can be at most {FollowUp.NoteMaxLength} characters.";

    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;
    private readonly AuditService _audit;

    public FollowUpService(ApplicationDbContext db, ClinicTime clinicTime, AuditService audit)
    {
        _db = db;
        _clinicTime = clinicTime;
        _audit = audit;
    }

    public DateOnly Today() => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

    // NotFound when the appointment doesn't exist OR isn't this clinician's (the same answer,
    // so an id can't be used to probe other clinicians' records).
    public async Task<FollowUpRequestResult> RequestAsync(int appointmentId, string? dueByText, string? note, string userId)
    {
        var appointment = await _db.Appointments
            .Where(a => a.Id == appointmentId && a.Practitioner.ApplicationUserId == userId)
            .Select(a => new
            {
                a.Id,
                a.Status,
                a.StartTime,
                PatientUserId = a.Patient.ApplicationUserId,
                HasFollowUp = _db.FollowUps.Any(f => f.AppointmentId == a.Id)
            })
            .SingleOrDefaultAsync();
        if (appointment == null)
            return FollowUpRequestResult.NotFound();

        if (appointment.Status != AppointmentStatuses.Completed)
            return FollowUpRequestResult.Refused(NotAttendedMessage);
        if (appointment.HasFollowUp)
            return FollowUpRequestResult.Refused(AlreadyRequestedMessage);

        // Check both fields, so the form can show every problem at once.
        string? dueByError = null;
        var dueBy = ConfirmationService.ParseDate(dueByText?.Trim());
        if (dueBy is null)
            dueByError = DueByMissingMessage;
        else if (dueBy.Value < Today())
            dueByError = DueByPastMessage;

        var cleanNote = CleanNote(note);
        var noteError = cleanNote is { Length: > FollowUp.NoteMaxLength } ? NoteTooLongMessage : null;

        if (dueByError != null || noteError != null)
            return FollowUpRequestResult.Invalid(dueByError, noteError);

        _db.FollowUps.Add(new FollowUp
        {
            AppointmentId = appointment.Id,
            DueBy = dueBy!.Value,
            Note = cleanNote,
            Status = FollowUpStatuses.Open,
            CreatedAt = _clinicTime.GetUtcNow(),
            CreatedByUserId = userId
        });

        try
        {
            // RecordAsync saves the follow-up and its audit row in ONE SaveChanges, so one is
            // never stored without the other. Summary: id and date only, never the note.
            await _audit.RecordAsync(userId, AuditAction.FollowUpRequested, appointment.PatientUserId,
                $"Appointment {appointment.Id}: follow-up due by {dueBy.Value:yyyy-MM-dd}");
        }
        catch (DbUpdateException)
        {
            // MySQL: another tab requested one a moment ago (unique AppointmentId).
            _db.ChangeTracker.Clear();
            return FollowUpRequestResult.Refused(AlreadyRequestedMessage);
        }

        return new FollowUpRequestResult(FollowUpRequestKind.Requested,
            $"Follow-up requested for the {appointment.StartTime:HH:mm} appointment, due {dueBy.Value:d MMMM yyyy}.");
    }

    // The clinician dashboard panel: Open and Booked follow-ups from this clinician's own
    // appointments. Overdue (still open after the due-by date) first, then by due-by date.
    public async Task<IReadOnlyList<ClinicianFollowUpRow>> ForClinicianAsync(string userId)
    {
        var today = Today();
        var rows = await _db.FollowUps
            .AsNoTracking()
            .Where(f => f.Appointment.Practitioner.ApplicationUserId == userId
                        && (f.Status == FollowUpStatuses.Open || f.Status == FollowUpStatuses.Booked))
            .Select(f => new { f.Id, f.Appointment.Patient.FullName, f.DueBy, f.Status })
            .ToListAsync();

        return rows
            .Select(f => new ClinicianFollowUpRow(f.Id, f.FullName, f.DueBy, f.Status,
                f.Status == FollowUpStatuses.Open && f.DueBy < today))
            .OrderByDescending(f => f.IsOverdue)
            .ThenBy(f => f.DueBy)
            .ThenBy(f => f.Id)
            .ToList();
    }

    // Task C3: the number next to "Follow-ups" in the reception menu. A count only, no patient data.
    public Task<int> CountOpenAsync() =>
        _db.FollowUps.CountAsync(f => f.Status == FollowUpStatuses.Open);

    // Trimmed, Windows line breaks counted as one character (as the browser's maxlength does),
    // and an empty note stored as no note.
    public static string? CleanNote(string? note)
    {
        var clean = note?.Replace("\r\n", "\n").Trim();
        return string.IsNullOrEmpty(clean) ? null : clean;
    }
}
