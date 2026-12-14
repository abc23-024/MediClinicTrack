using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Task B2: "My day" on the Clinician dashboard.
// - only appointments whose practitioner is linked to the signed-in account (task B1)
// - one day in clinic local time; earliest first, cancelled ones after the others
// - the reason for visit is read through Appointment.AppointmentRequest, so it stays
//   encrypted in one place and is never copied
// - opening the day writes ONE ClinicianDayViewed audit row; its summary is the date only
// Task B3: the clinician records the outcome (Attended / Did not attend) of an appointment
// that has started. Rules are in RecordOutcomeAsync.
public class ClinicianDayService
{
    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;
    private readonly AuditService _audit;

    public ClinicianDayService(ApplicationDbContext db, ClinicTime clinicTime, AuditService audit)
    {
        _db = db;
        _clinicTime = clinicTime;
        _audit = audit;
    }

    public DateOnly Today() => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

    // Anything that isn't a valid yyyy-MM-dd date falls back to today (clinic time).
    public DateOnly ParseDateOrToday(string? value) => ConfirmationService.ParseDate(value) ?? Today();

    // Builds the day and records that the clinician viewed it. No audit row when the account
    // has no linked practitioner: then no patient data is shown.
    public async Task<ClinicianDayViewModel> OpenDayAsync(string userId, DateOnly date)
    {
        var day = await GetDayAsync(userId, date);
        if (day.IsLinked)
        {
            await _audit.RecordAsync(userId, AuditAction.ClinicianDayViewed, null,
                $"Viewed own appointments for {date:yyyy-MM-dd}");
        }
        return day;
    }

    // Read-only: no audit row. OpenDayAsync is what the page calls.
    public async Task<ClinicianDayViewModel> GetDayAsync(string userId, DateOnly date)
    {
        var practitioner = await _db.Practitioners
            .AsNoTracking()
            .Where(p => p.ApplicationUserId == userId)
            .Select(p => new { p.Id, p.FullName })
            .SingleOrDefaultAsync();

        if (practitioner == null)
            return new ClinicianDayViewModel { Date = date, Today = Today(), IsLinked = false };

        var now = _clinicTime.GetLocalNow();
        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var rows = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.PractitionerId == practitioner.Id && a.StartTime >= dayStart && a.StartTime < dayEnd)
            .Select(a => new ClinicianDayRow(
                a.Id,
                a.StartTime,
                a.EndTime,
                a.Patient.FullName,
                a.Status,
                a.AppointmentRequest != null ? a.AppointmentRequest.Reason : null,
                a.Status == AppointmentStatuses.Scheduled && a.StartTime <= now,
                // Task C2: the follow-up's due-by date, if one was requested.
                _db.FollowUps.Where(f => f.AppointmentId == a.Id).Select(f => (DateOnly?)f.DueBy).FirstOrDefault()))
            .ToListAsync();

        return new ClinicianDayViewModel
        {
            Date = date,
            Today = Today(),
            IsLinked = true,
            PractitionerName = practitioner.FullName,
            Appointments = rows
                .OrderBy(r => r.Status == AppointmentStatuses.Cancelled)
                .ThenBy(r => r.StartTime)
                .ToList()
        };
    }

    // ---- Task B3: recording the outcome ----

    public const string AlreadyRecordedMessage = "The outcome of this appointment has already been recorded.";
    public const string CancelledMessage = "This appointment was cancelled, so no outcome can be recorded.";
    public const string NotStartedMessage = "This appointment hasn't started yet. Record the outcome after its start time.";

    // outcome must be AppointmentStatuses.Completed (Attended) or Missed (Did not attend).
    // NotFound when the appointment doesn't exist OR its practitioner isn't linked to this
    // account (the same answer, so the id can't be used to probe other clinicians' records).
    public async Task<OutcomeResult> RecordOutcomeAsync(int appointmentId, string outcome, string userId)
    {
        if (outcome != AppointmentStatuses.Completed && outcome != AppointmentStatuses.Missed)
            return new OutcomeResult(OutcomeResultKind.Refused, "Choose Attended or Did not attend.");

        var appointment = await _db.Appointments
            .Where(a => a.Id == appointmentId && a.Practitioner.ApplicationUserId == userId)
            .Select(a => new { a.Id, a.Status, a.StartTime, PatientUserId = a.Patient.ApplicationUserId })
            .SingleOrDefaultAsync();
        if (appointment == null)
            return new OutcomeResult(OutcomeResultKind.NotFound, "That appointment was not found.");

        var refusal = Refusal(appointment.Status, appointment.StartTime);
        if (refusal != null)
            return new OutcomeResult(OutcomeResultKind.Refused, refusal);

        var label = AppointmentStatuses.Label(outcome);
        await using (var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync() : null)
        {
            if (tx != null)
            {
                // MySQL: change the status only if it is STILL Scheduled, in one statement, so two
                // clicks at the same moment (two tabs) give exactly one recorded outcome.
                var changed = await _db.Appointments
                    .Where(a => a.Id == appointmentId && a.Status == AppointmentStatuses.Scheduled)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, outcome));
                if (changed == 0)
                    return new OutcomeResult(OutcomeResultKind.Refused, AlreadyRecordedMessage);
            }
            else
            {
                // The in-memory test database has no ExecuteUpdate and no transactions.
                var tracked = await _db.Appointments.SingleAsync(a => a.Id == appointmentId);
                tracked.Status = outcome;
            }

            // Summary: the appointment id and the fixed outcome label only. No names, no reason.
            await _audit.RecordAsync(userId, AuditAction.AppointmentOutcomeRecorded, appointment.PatientUserId,
                $"Appointment {appointment.Id}: {label}");

            if (tx != null)
                await tx.CommitAsync();
        }

        return new OutcomeResult(OutcomeResultKind.Recorded,
            $"Recorded {label} for the {appointment.StartTime:HH:mm} appointment.");
    }

    private string? Refusal(string status, DateTime startTime)
    {
        if (status == AppointmentStatuses.Cancelled)
            return CancelledMessage;
        if (status != AppointmentStatuses.Scheduled)
            return AlreadyRecordedMessage;
        if (startTime > _clinicTime.GetLocalNow())
            return NotStartedMessage;
        return null;
    }
}
