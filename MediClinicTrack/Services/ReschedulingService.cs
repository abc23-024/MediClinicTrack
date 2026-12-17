using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MediClinicTrack.Services;

// Task A4: reception moves a scheduled, future appointment to a free slot.
// The booking itself is BookingService.BookAppointmentAsync (unchanged); this class adds the
// reschedule rules around it, the same way FollowUpBookingService does:
// - on MySQL: book the new appointment, release the original with a CONDITIONAL update
//   (only while it is still Scheduled and has not started), move the request / follow-up links
//   and write the audit row, all in ONE transaction. If the original was already changed, or
//   its start time has passed, everything rolls back.
// - in-memory tests (no transactions, no ExecuteUpdate): if someone else changed the original
//   meanwhile, or it has started, our new appointment is cancelled (never deleted).
// - every showing of the page writes one RescheduleViewed audit row (OpenPageAsync).
// - audit summaries hold ids and times only: no names, never the reason for visit
public class ReschedulingService
{
    public const string ChangedByOtherMessage = "This appointment was just changed by someone else.";

    private readonly ApplicationDbContext _db;
    private readonly SlotService _slots;
    private readonly BookingService _booking;
    private readonly AuditService _audit;
    private readonly ClinicTime _clinicTime;

    public ReschedulingService(ApplicationDbContext db, SlotService slots, BookingService booking,
        AuditService audit, ClinicTime clinicTime)
    {
        _db = db;
        _slots = slots;
        _booking = booking;
        _audit = audit;
        _clinicTime = clinicTime;
    }

    // Only Scheduled appointments that have not started yet can be moved. Null means it can.
    public static string? RefusedReason(string status, DateTime startTime, DateTime now)
    {
        if (status != AppointmentStatuses.Scheduled)
            return "Only scheduled appointments can be moved. This appointment's status is " +
                   AppointmentStatuses.Label(status) + ".";
        if (startTime <= now)
            return "This appointment has already started, so it can't be moved.";
        return null;
    }

    // The ONLY way to get the Reschedule page: the GET and every POST that shows the page again
    // (slot taken, bad input, refused panel) come through here. The page shows a patient's
    // appointment, so each showing writes one RescheduleViewed row (target: the patient's account;
    // summary: ids only, no names, times, reason or notes). Null means there is no such
    // appointment (404), and then nothing is written.
    public async Task<RescheduleViewModel?> OpenPageAsync(int appointmentId, int? practitionerId,
        string? dateText, string actorUserId)
    {
        var page = await BuildPageAsync(appointmentId, practitionerId, dateText);
        if (page is null) return null;

        await _audit.RecordAsync(actorUserId, AuditAction.RescheduleViewed, page.Value.PatientUserId,
            ViewedSummary(appointmentId));
        return page.Value.Model;
    }

    public static string ViewedSummary(int appointmentId) =>
        $"Appointment {appointmentId} reschedule page opened";

    // Everything the Reschedule page shows, plus the patient's account id for the audit row.
    // Defaults: the same practitioner and the same day as the current appointment.
    private async Task<(RescheduleViewModel Model, string PatientUserId)?> BuildPageAsync(
        int appointmentId, int? practitionerId, string? dateText)
    {
        var a = await _db.Appointments
            .AsNoTracking()
            .Where(x => x.Id == appointmentId)
            .Select(x => new
            {
                x.Id,
                PatientUserId = x.Patient.ApplicationUserId,
                PatientName = x.Patient.FullName,
                x.PractitionerId,
                PractitionerName = x.Practitioner.FullName,
                x.Practitioner.FacilityId,
                FacilityName = x.Practitioner.Facility!.Name,
                x.StartTime,
                x.EndTime,
                x.Status
            })
            .FirstOrDefaultAsync();
        if (a is null) return null;

        var model = new RescheduleViewModel
        {
            AppointmentId = a.Id,
            PatientName = a.PatientName,
            CurrentPractitionerName = a.PractitionerName,
            FacilityName = a.FacilityName,
            StartTime = a.StartTime,
            EndTime = a.EndTime,
            StatusLabel = AppointmentStatuses.Label(a.Status),
            RefusedReason = RefusedReason(a.Status, a.StartTime, _clinicTime.GetLocalNow()),
            Date = DateOnly.FromDateTime(a.StartTime)
        };

        // Cancelled, attended, missed or already started: details only, no form.
        if (!model.CanReschedule) return (model, a.PatientUserId);

        var date = ConfirmationService.ParseDate(dateText);
        if (!string.IsNullOrWhiteSpace(dateText) && date is null)
            model.Notice = "That date was not understood, so the appointment's current day is used.";
        if (date is not null)
            model.Date = date.Value;

        var practitioners = await _db.Practitioners
            .AsNoTracking()
            .Where(p => p.FacilityId == a.FacilityId && p.IsActive)
            .OrderBy(p => p.FullName).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.FullName, p.Specialty })
            .ToListAsync();

        var wanted = practitionerId ?? a.PractitionerId;
        var chosen = practitioners.FirstOrDefault(p => p.Id == wanted);
        if (practitionerId is not null && chosen is null)
            model.Notice = "That practitioner is not available at this facility. Choose one from the list.";
        else if (practitionerId is null && chosen is null)
            model.Notice = $"{a.PractitionerName} is no longer active. Choose another practitioner.";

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

        return (model, a.PatientUserId);
    }

    public async Task<RescheduleOutcome> RescheduleAsync(int appointmentId, int practitionerId, string? startTimeText, string actorUserId)
    {
        var original = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.Id == appointmentId)
            .Select(a => new OriginalAppointment(
                a.Id, a.PatientId, a.Status, a.StartTime, a.Practitioner.FacilityId,
                a.Patient.ApplicationUserId, a.AppointmentRequestId))
            .FirstOrDefaultAsync();
        if (original is null)
            return new RescheduleOutcome(RescheduleOutcomeKind.NotFound, "That appointment was not found.");

        var refused = RefusedReason(original.Status, original.StartTime, _clinicTime.GetLocalNow());
        if (refused is not null)
            return new RescheduleOutcome(RescheduleOutcomeKind.Refused, refused);

        var startTime = ConfirmationService.ParseSlot(startTimeText);
        if (startTime is null)
            return new RescheduleOutcome(RescheduleOutcomeKind.Failed, "Choose one of the free times shown.");

        // Active, and at the same facility as the original appointment's practitioner.
        var practitionerOk = await _db.Practitioners.AsNoTracking()
            .AnyAsync(p => p.Id == practitionerId && p.IsActive && p.FacilityId == original.FacilityId);
        if (!practitionerOk)
            return new RescheduleOutcome(RescheduleOutcomeKind.Failed,
                "Choose a practitioner who works at the same facility as the current appointment.");

        var booking = new BookingRequest
        {
            PatientId = original.PatientId,
            PractitionerId = practitionerId,
            FacilityId = original.FacilityId,
            StartTime = startTime.Value
        };

        // Two paths, side by side on purpose (same as FollowUpBookingService):
        // - MySQL: ONE transaction, started BEFORE BookingService runs. BookingService has no
        //   transaction of its own and shares this DbContext, so its save joins ours.
        // - In-memory test database: no transactions and no ExecuteUpdate, so an extra
        //   appointment is cancelled instead (compensation).
        return _db.Database.IsRelational()
            ? await RescheduleInTransactionAsync(original, booking, actorUserId)
            : await RescheduleWithCompensationAsync(original, booking, actorUserId);
    }

    private async Task<RescheduleOutcome> RescheduleInTransactionAsync(OriginalAppointment original,
        BookingRequest booking, string actorUserId)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            // 1. The new appointment. Valid slot, not taken, not in the past: all BookingService.
            var result = await _booking.BookAppointmentAsync(booking);
            if (!result.Success || result.AppointmentId is not int newId)
            {
                await RollBackAsync(tx);
                return new RescheduleOutcome(RescheduleOutcomeKind.Failed, result.Message);
            }

            // 2. Release the original, but ONLY if it is still Scheduled AND has not started yet.
            //    The UPDATE reads the current row (not our snapshot) and locks it, so if another
            //    receptionist moved or cancelled it first, or the clock passed its start time while
            //    we were booking, no row matches and our whole attempt is undone.
            //    "now" is read once here, from the same clinic clock as RefusedReason, and used
            //    for both the UPDATE and the message.
            var now = _clinicTime.GetLocalNow();
            var released = await _db.Appointments
                .Where(a => a.Id == original.Id &&
                    a.Status == AppointmentStatuses.Scheduled
                    && a.StartTime > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(
                        a => a.Status,
                        AppointmentStatuses.Cancelled)
                    .SetProperty(
                        a => a.CancellationReason,
                        CancellationReasons.Rescheduled));
            if (released == 0)
            {
                await RollBackAsync(tx);
                return NotReleased(original, now);
            }

            // 3. The request link. AppointmentRequestId is a unique index, so clear it on the
            //    original first, then set it on the new appointment.
            if (original.AppointmentRequestId is int requestId)
            {
                await _db.Appointments
                    .Where(a => a.Id == original.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AppointmentRequestId, (int?)null));
                await _db.Appointments
                    .Where(a => a.Id == newId)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AppointmentRequestId, (int?)requestId));
            }

            // 4. A follow-up that was booked as the original now points at the new appointment.
            await _db.FollowUps
                .Where(f => f.BookedAppointmentId == original.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.BookedAppointmentId, (int?)newId));

            // 5. Audit, then commit.
            await _audit.RecordAsync(actorUserId, AuditAction.AppointmentRescheduled, original.PatientUserId,
                AuditSummary(original.Id, original.StartTime, newId, booking.StartTime));

            await tx.CommitAsync();
            return Rescheduled(newId, booking.StartTime);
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

    private async Task<RescheduleOutcome> RescheduleWithCompensationAsync(OriginalAppointment original,
        BookingRequest booking, string actorUserId)
    {
        var result = await _booking.BookAppointmentAsync(booking);

        // A taken slot (or any other refusal) books nothing, and the original stays.
        if (!result.Success || result.AppointmentId is not int newId)
            return new RescheduleOutcome(RescheduleOutcomeKind.Failed, result.Message);

        // Another receptionist may have moved or cancelled the original while we were booking,
        // or the clock may have passed its start time. Same rule as the MySQL UPDATE, with
        // "now" read once.
        var now = _clinicTime.GetLocalNow();
        var current = await _db.Appointments.AsNoTracking()
            .Where(a => a.Id == original.Id)
            .Select(a => new { a.Status, a.StartTime })
            .FirstAsync();
        if (current.Status != AppointmentStatuses.Scheduled || current.StartTime <= now)
        {
            await CancelAppointmentAsync(newId);
            return NotReleased(original, now);
        }

        // Release the original and take its request link off it (unique index: clear first).
        var old = await _db.Appointments.FirstAsync(a => a.Id == original.Id);
        var requestId = old.AppointmentRequestId;
        old.Status = AppointmentStatuses.Cancelled;
        old.CancellationReason = CancellationReasons.Rescheduled;
        old.AppointmentRequestId = null;
        await _db.SaveChangesAsync();

        if (requestId is not null)
        {
            var moved = await _db.Appointments.FirstAsync(a => a.Id == newId);
            moved.AppointmentRequestId = requestId;
            await _db.SaveChangesAsync();
        }

        var followUps = await _db.FollowUps.Where(f => f.BookedAppointmentId == original.Id).ToListAsync();
        foreach (var f in followUps) f.BookedAppointmentId = newId;
        if (followUps.Count > 0) await _db.SaveChangesAsync();

        await _audit.RecordAsync(actorUserId, AuditAction.AppointmentRescheduled, original.PatientUserId,
            AuditSummary(original.Id, original.StartTime, newId, booking.StartTime));

        return Rescheduled(newId, booking.StartTime);
    }

    private async Task RollBackAsync(IDbContextTransaction tx)
    {
        // Clear first: whatever happens to the rollback, nothing from this attempt may be
        // saved by a later SaveChanges on this context.
        _db.ChangeTracker.Clear();
        await tx.RollbackAsync();
    }

    // In-memory path only. Appointments are never deleted: the extra one is cancelled,
    // which also frees the slot.
    private async Task CancelAppointmentAsync(int appointmentId)
    {
        var appointment = await _db.Appointments.FirstAsync(a => a.Id == appointmentId);
        appointment.Status = AppointmentStatuses.Cancelled;
        await _db.SaveChangesAsync();
    }

    // Ids and times only: no names, never the reason for visit.
    public static string AuditSummary(int oldId, DateTime oldStart, int newId, DateTime newStart) =>
        $"Appointment {oldId} on {oldStart.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} " +
        $"moved to appointment {newId} on {newStart.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";

    private static RescheduleOutcome ChangedByOther() =>
        new(RescheduleOutcomeKind.ChangedByOther, ChangedByOtherMessage);

    // The original could not be released. If its start time has passed, say so (same words as
    // the page's refused panel); otherwise someone else changed it first.
    private static RescheduleOutcome NotReleased(OriginalAppointment original, DateTime now) =>
        original.StartTime <= now
            ? new(RescheduleOutcomeKind.Refused, RefusedReason(AppointmentStatuses.Scheduled, original.StartTime, now)!)
            : ChangedByOther();

    private static RescheduleOutcome Rescheduled(int newId, DateTime startTime) =>
        new(RescheduleOutcomeKind.Rescheduled,
            "Appointment moved to " +
            startTime.ToString("ddd d MMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture) + ".",
            newId,
            DateOnly.FromDateTime(startTime));

    private sealed record OriginalAppointment(
        int Id, int PatientId, string Status, DateTime StartTime, int FacilityId,
        string PatientUserId, int? AppointmentRequestId);
}
