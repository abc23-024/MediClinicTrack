using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Task C3: reception books an appointment for an open follow-up.
// The booking itself is BookingService.BookAppointmentAsync (unchanged); this class adds the
// follow-up rules around it, the same way ConfirmationService does for requests:
// - on MySQL: book, re-check, save Booked + BookedAppointmentId and the audit row, all in ONE
//   transaction (Status is a concurrency token); any failure rolls the whole attempt back
// - in-memory tests (no transactions): if someone else booked the follow-up meanwhile, our new
//   appointment is cancelled (never deleted), so the patient ends up with exactly one
// - audit summaries hold ids and the time only: no names, never the note
public class FollowUpBookingService
{
    public const string BookedByOtherMessage = "This follow-up was just booked by someone else.";
    public const string AlreadyBookedMessage = "This follow-up has already been booked.";

    private readonly ApplicationDbContext _db;
    private readonly SlotService _slots;
    private readonly BookingService _booking;
    private readonly AuditService _audit;
    private readonly ClinicTime _clinicTime;

    public FollowUpBookingService(ApplicationDbContext db, SlotService slots, BookingService booking,
        AuditService audit, ClinicTime clinicTime)
    {
        _db = db;
        _slots = slots;
        _booking = booking;
        _audit = audit;
        _clinicTime = clinicTime;
    }

    public DateOnly Today() => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

    // /Reception/FollowUps: open follow-ups, overdue first, then by due-by date. Writes ONE
    // FollowUpsViewed audit row; its summary is the number shown, never names or notes.
    public async Task<ReceptionFollowUpListViewModel> OpenListAsync(string actorUserId)
    {
        var today = Today();
        var rows = await _db.FollowUps
            .AsNoTracking()
            .Where(f => f.Status == FollowUpStatuses.Open)
            .Select(f => new
            {
                f.Id,
                PatientName = f.Appointment.Patient.FullName,
                PractitionerName = f.Appointment.Practitioner.FullName,
                FacilityName = f.Appointment.Practitioner.Facility!.Name,
                f.DueBy,
                f.Note
            })
            .ToListAsync();

        var model = new ReceptionFollowUpListViewModel
        {
            Today = today,
            // Overdue ones have the earliest due-by dates, so this puts them first.
            Rows = rows
                .OrderBy(r => r.DueBy).ThenBy(r => r.Id)
                .Select(r => new ReceptionFollowUpRow(r.Id, r.PatientName, r.PractitionerName, r.FacilityName,
                    r.DueBy, r.DueBy < today, r.Note))
                .ToList()
        };

        await _audit.RecordAsync(actorUserId, AuditAction.FollowUpsViewed, null,
            $"Viewed open follow-ups ({model.Rows.Count} shown)");
        return model;
    }

    // Everything the Book page shows. Null means there is no such follow-up (404).
    // Practitioner defaults to the original one; the day defaults to the due-by date (today if
    // that has already passed, since nothing can be booked in the past).
    public async Task<FollowUpBookViewModel?> GetPageAsync(int followUpId, int? practitionerId, string? dateText)
    {
        var f = await _db.FollowUps
            .AsNoTracking()
            .Where(x => x.Id == followUpId)
            .Select(x => new
            {
                x.Id,
                PatientName = x.Appointment.Patient.FullName,
                OriginalPractitionerId = x.Appointment.PractitionerId,
                OriginalPractitionerName = x.Appointment.Practitioner.FullName,
                x.Appointment.Practitioner.FacilityId,
                FacilityName = x.Appointment.Practitioner.Facility!.Name,
                x.DueBy,
                x.Note,
                x.Status
            })
            .FirstOrDefaultAsync();
        if (f is null) return null;

        var today = Today();
        var model = new FollowUpBookViewModel
        {
            FollowUpId = f.Id,
            PatientName = f.PatientName,
            OriginalPractitionerName = f.OriginalPractitionerName,
            FacilityName = f.FacilityName,
            DueBy = f.DueBy,
            Today = today,
            Note = f.Note,
            Status = f.Status,
            Date = f.DueBy < today ? today : f.DueBy
        };

        // Already booked or closed: details only, no form.
        if (!model.IsOpen) return model;

        var date = ConfirmationService.ParseDate(dateText);
        if (!string.IsNullOrWhiteSpace(dateText) && date is null)
            model.Notice = "That date was not understood, so the due-by date is used.";
        if (date is not null)
            model.Date = date.Value;

        var practitioners = await _db.Practitioners
            .AsNoTracking()
            .Where(p => p.FacilityId == f.FacilityId && p.IsActive)
            .OrderBy(p => p.FullName).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.FullName, p.Specialty })
            .ToListAsync();

        var wanted = practitionerId ?? f.OriginalPractitionerId;
        var chosen = practitioners.FirstOrDefault(p => p.Id == wanted);
        if (practitionerId is not null && chosen is null)
            model.Notice = "That practitioner is not available at this facility. Choose one from the list.";
        else if (practitionerId is null && chosen is null)
            model.Notice = $"{f.OriginalPractitionerName} is no longer active. Choose another practitioner.";

        model.Practitioners = practitioners
            .Select(p => new SelectListItem(
                string.IsNullOrWhiteSpace(p.Specialty) ? p.FullName : $"{p.FullName} ({p.Specialty})",
                p.Id.ToString(CultureInfo.InvariantCulture),
                p.Id == chosen?.Id))
            .ToList();

        if (chosen is not null)
        {
            model.PractitionerId = chosen.Id;
            model.PractitionerName = chosen.FullName;
            model.Slots = (await _slots.GetFreeSlotsAsync(chosen.Id, model.Date))
                .Select(s => new ConfirmSlotOption(s.StartTime, s.EndTime))
                .ToList();
        }

        return model;
    }

    public async Task<FollowUpBookOutcome> BookAsync(int followUpId, int practitionerId, string? startTimeText, string actorUserId)
    {
        var followUp = await _db.FollowUps.FirstOrDefaultAsync(f => f.Id == followUpId);
        if (followUp is null)
            return new FollowUpBookOutcome(FollowUpBookOutcomeKind.NotFound, "That follow-up was not found.");

        if (followUp.Status != FollowUpStatuses.Open)
            return new FollowUpBookOutcome(FollowUpBookOutcomeKind.AlreadyBooked, AlreadyBookedMessage);

        var startTime = ConfirmationService.ParseSlot(startTimeText);
        if (startTime is null)
            return new FollowUpBookOutcome(FollowUpBookOutcomeKind.Failed, "Choose one of the free times shown.");

        var original = await _db.Appointments.AsNoTracking()
            .Where(a => a.Id == followUp.AppointmentId)
            .Select(a => new { a.PatientId, a.Practitioner.FacilityId, PatientUserId = a.Patient.ApplicationUserId })
            .FirstAsync();

        // Same facility as the original appointment, and active.
        var practitionerOk = await _db.Practitioners.AsNoTracking()
            .AnyAsync(p => p.Id == practitionerId && p.IsActive && p.FacilityId == original.FacilityId);
        if (!practitionerOk)
            return new FollowUpBookOutcome(FollowUpBookOutcomeKind.Failed,
                "Choose a practitioner who works at the same facility as the original appointment.");

        var booking = new BookingRequest
        {
            PatientId = original.PatientId,
            PractitionerId = practitionerId,
            FacilityId = original.FacilityId,
            StartTime = startTime.Value
        };

        // Two paths, side by side on purpose:
        // - MySQL: ONE transaction around everything, started BEFORE BookingService runs.
        //   BookingService has no transaction of its own and uses the same DbContext, so its
        //   save of the new appointment joins ours. Any failure rolls back the whole attempt,
        //   so a booked appointment can never be left behind with the follow-up still Open.
        // - In-memory test database: it has no transactions, so the extra appointment is
        //   cancelled instead (compensation). This keeps the in-memory race tests meaningful.
        return _db.Database.IsRelational()
            ? await BookInTransactionAsync(followUp, booking, original.PatientUserId, actorUserId)
            : await BookWithCompensationAsync(followUp, booking, original.PatientUserId, actorUserId);
    }

    private async Task<FollowUpBookOutcome> BookInTransactionAsync(FollowUp followUp, BookingRequest booking,
        string? patientUserId, string actorUserId)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            // The booking rules (valid slot, not taken, not in the past) all live in BookingService.
            var result = await _booking.BookAppointmentAsync(booking);
            if (!result.Success || result.AppointmentId is not int appointmentId)
            {
                await RollBackAsync(tx);
                return new FollowUpBookOutcome(FollowUpBookOutcomeKind.Failed, result.Message);
            }

            // Early exit only. Under MySQL REPEATABLE READ this plain read may not see another
            // receptionist's commit (it reads our transaction's snapshot). The real guard is the
            // Status concurrency token below: the UPDATE uses a current read, so if the follow-up
            // is no longer Open it matches no row and EF throws DbUpdateConcurrencyException.
            if (await CurrentStatusAsync(followUp.Id) != FollowUpStatuses.Open)
            {
                await RollBackAsync(tx);
                return BookedByOther();
            }

            followUp.Status = FollowUpStatuses.Booked;
            followUp.BookedAppointmentId = appointmentId;
            await _db.SaveChangesAsync();

            await _audit.RecordAsync(actorUserId, AuditAction.FollowUpBooked, patientUserId,
                AuditSummary(followUp.Id, appointmentId, booking.StartTime));

            await tx.CommitAsync();
            return Booked(appointmentId, booking.StartTime);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone booked this follow-up first: nothing from our attempt is kept.
            await RollBackAsync(tx);
            return BookedByOther();
        }
        catch
        {
            // Any other failure (e.g. the audit insert): undo everything, then let the error
            // surface. If the rollback itself fails, the transaction is abandoned on dispose
            // anyway, and the original error is the one worth reporting.
            try { await RollBackAsync(tx); } catch { }
            throw;
        }
    }

    private async Task<FollowUpBookOutcome> BookWithCompensationAsync(FollowUp followUp, BookingRequest booking,
        string? patientUserId, string actorUserId)
    {
        var result = await _booking.BookAppointmentAsync(booking);

        // A taken slot (or any other refusal) books nothing, and the follow-up stays Open.
        if (!result.Success || result.AppointmentId is not int appointmentId)
            return new FollowUpBookOutcome(FollowUpBookOutcomeKind.Failed, result.Message);

        // Another receptionist may have booked this follow-up while we were booking.
        if (await CurrentStatusAsync(followUp.Id) != FollowUpStatuses.Open)
        {
            await CancelAppointmentAsync(appointmentId);
            return BookedByOther();
        }

        followUp.Status = FollowUpStatuses.Booked;
        followUp.BookedAppointmentId = appointmentId;
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Status is a concurrency token: someone booked it between our check and our save.
            _db.ChangeTracker.Clear();
            await CancelAppointmentAsync(appointmentId);
            return BookedByOther();
        }

        await _audit.RecordAsync(actorUserId, AuditAction.FollowUpBooked, patientUserId,
            AuditSummary(followUp.Id, appointmentId, booking.StartTime));

        return Booked(appointmentId, booking.StartTime);
    }

    private Task<string> CurrentStatusAsync(int followUpId) =>
        _db.FollowUps.AsNoTracking()
            .Where(f => f.Id == followUpId)
            .Select(f => f.Status)
            .FirstAsync();

    private async Task RollBackAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx)
    {
        // Clear first: whatever happens to the rollback, nothing from this attempt may be
        // saved by a later SaveChanges on this context.
        _db.ChangeTracker.Clear();
        await tx.RollbackAsync();
    }

    // Ids and the time only: no names, never the note.
    private static string AuditSummary(int followUpId, int appointmentId, DateTime startTime) =>
        $"Follow-up {followUpId} booked as appointment {appointmentId} on " +
        startTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static FollowUpBookOutcome BookedByOther() =>
        new(FollowUpBookOutcomeKind.BookedByOther, BookedByOtherMessage);

    private static FollowUpBookOutcome Booked(int appointmentId, DateTime startTime) =>
        new(FollowUpBookOutcomeKind.Booked,
            "Follow-up booked for " +
            startTime.ToString("ddd d MMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture) + ".",
            appointmentId);

    // In-memory path only (see BookAsync).
    // Appointments are never deleted: the extra one is cancelled, which also frees the slot.
    private async Task CancelAppointmentAsync(int appointmentId)
    {
        var appointment = await _db.Appointments.FirstAsync(a => a.Id == appointmentId);
        appointment.Status = AppointmentStatuses.Cancelled;
        await _db.SaveChangesAsync();
    }
}
