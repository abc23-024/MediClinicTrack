using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services
{
    // US05 tasks 5.2/5.3 (Bokamoso, PR #30): a receptionist confirms a pending request
    // into a real appointment. The booking itself is BookingService.BookAppointmentAsync
    // (US04); this class only adds the request rules around it and the audit entry.
    public class ConfirmationService
    {
        public const string SlotFormat = "yyyy-MM-ddTHH:mm";
        public const string ConfirmedByOtherMessage = "This request was just confirmed by someone else.";

        private readonly ApplicationDbContext _db;
        private readonly SlotService _slots;
        private readonly BookingService _booking;
        private readonly AuditService _audit;

        public ConfirmationService(ApplicationDbContext db, SlotService slots, BookingService booking, AuditService audit)
        {
            _db = db;
            _slots = slots;
            _booking = booking;
            _audit = audit;
        }

        // "2026-12-10T09:20" -> clinic local time (DateTimeKind.Unspecified, as BookingService expects).
        public static DateTime? ParseSlot(string? value) =>
            DateTime.TryParseExact(value, SlotFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t
                : null;

        public static DateOnly? ParseDate(string? value) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            && d.Year is >= 2000 and <= 2100
                ? d
                : null;

        // Everything the confirm page shows. Null means there is no such request (404).
        public async Task<ConfirmRequestViewModel?> GetPageAsync(int requestId, int? practitionerId, string? dateText)
        {
            var request = await _db.AppointmentRequests
                .AsNoTracking()
                .Where(r => r.Id == requestId)
                                .Select(r => new
                                {
                                    r.Id,
                                    r.TrackingReference,
                                    PatientName = r.Patient.FullName,
                                    PatientApplicationUserId = r.Patient.ApplicationUserId, // D-19: for audit target user
                                    r.FacilityId,
                                    FacilityName = r.Facility.Name,
                                    r.TargetDate,
                                    r.Reason,
                                    r.Status
                                })
                .FirstOrDefaultAsync();

            if (request is null) return null;

            var model = new ConfirmRequestViewModel
            {
                RequestId = request.Id,
                TrackingReference = request.TrackingReference,
                PatientName = request.PatientName,
                PatientApplicationUserId = request.PatientApplicationUserId,   // <-- ADD
                FacilityName = request.FacilityName,
                TargetDate = request.TargetDate,
                Reason = request.Reason,
                Status = request.Status,
                Date = request.TargetDate
            };

            // Already confirmed, declined or cancelled: show the details only, no form.
            if (!model.IsPending) return model;

            var date = ParseDate(dateText);
            if (!string.IsNullOrWhiteSpace(dateText) && date is null)
                model.Notice = "That date was not understood, so the date the patient wants is used.";
            model.Date = date ?? request.TargetDate;

            // Only active practitioners who work at the request's facility.
            var practitioners = await _db.Practitioners
                .AsNoTracking()
                .Where(p => p.FacilityId == request.FacilityId && p.IsActive)
                .OrderBy(p => p.FullName).ThenBy(p => p.Id)
                .Select(p => new { p.Id, p.FullName, p.Specialty })
                .ToListAsync();

            var chosen = practitionerId is int pid ? practitioners.FirstOrDefault(p => p.Id == pid) : null;
            if (practitionerId is not null && chosen is null)
                model.Notice = "That practitioner is not available at this facility. Choose one from the list.";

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

        public async Task<ConfirmOutcome> ConfirmAsync(int requestId, int practitionerId, string? startTimeText, string actorUserId)
        {
            // E2/D-11: include Patient so the audit entry can record the patient as target user.
            var request = await _db.AppointmentRequests
                .Include(r => r.Patient)
                .FirstOrDefaultAsync(r => r.Id == requestId);

            if (request is null)
                return new ConfirmOutcome(ConfirmOutcomeKind.NotFound, "That request was not found.");

            if (request.Status != AppointmentRequestStatuses.Pending)
                return new ConfirmOutcome(ConfirmOutcomeKind.AlreadyHandled,
                    $"This request has already been handled (status: {request.Status}).");

            var startTime = ParseSlot(startTimeText);
            if (startTime is null)
                return new ConfirmOutcome(ConfirmOutcomeKind.Failed, "Choose one of the free times shown.");

            // The practitioner must be active and work at the facility the patient asked for.
            var practitionerOk = await _db.Practitioners.AsNoTracking()
                .AnyAsync(p => p.Id == practitionerId && p.IsActive && p.FacilityId == request.FacilityId);
            if (!practitionerOk)
                return new ConfirmOutcome(ConfirmOutcomeKind.Failed,
                    "Choose a practitioner who works at the facility the patient asked for.");

            // E1/D-12: wrap booking + status change + audit in one transaction on MySQL.
            // The in-memory test database has no transactions, so it falls back to compensation.
            await using var tx = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync()
                : null;

            int? bookedAppointmentId = null;

            try
            {
                // Bokamoso's approach: the booking rules (valid slot, not taken, not in the past)
                // all live in BookingService. Because it shares the same scoped DbContext,
                // its SaveChangesAsync joins our open transaction on MySQL.
                var result = await _booking.BookAppointmentAsync(new BookingRequest
                {
                    PatientId = request.PatientId,
                    PractitionerId = practitionerId,
                    FacilityId = request.FacilityId,
                    StartTime = startTime.Value
                });

                if (!result.Success || result.AppointmentId is not int appointmentId)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync();
                        _db.ChangeTracker.Clear();
                    }

                    return new ConfirmOutcome(ConfirmOutcomeKind.Failed, result.Message);
                }

                bookedAppointmentId = appointmentId;

                // Same-request race: another receptionist may have confirmed this request while
                // we were booking. Read the status fresh from the database right before saving.
                var currentStatus = await _db.AppointmentRequests.AsNoTracking()
                    .Where(r => r.Id == requestId)
                    .Select(r => r.Status)
                    .FirstAsync();

                if (currentStatus != AppointmentRequestStatuses.Pending)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync();
                        _db.ChangeTracker.Clear();
                    }
                    else
                    {
                        await CancelAppointmentAsync(appointmentId);
                    }

                    return new ConfirmOutcome(ConfirmOutcomeKind.ConfirmedByOther, ConfirmedByOtherMessage);
                }

                // Task B2: the appointment remembers which request it came from.
                var appointment = await _db.Appointments.FirstAsync(a => a.Id == appointmentId);

                request.Status = AppointmentRequestStatuses.Confirmed;
                appointment.AppointmentRequestId = request.Id;

                // Save the status/link FIRST so a concurrency failure happens before any audit row.
                try
                {
                    await _db.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Status is a concurrency token: someone changed it between our check and our save.
                    if (tx is not null)
                    {
                        await tx.RollbackAsync();
                        _db.ChangeTracker.Clear();
                    }
                    else
                    {
                        _db.ChangeTracker.Clear();
                        await CancelAppointmentAsync(appointmentId);
                    }

                    return new ConfirmOutcome(ConfirmOutcomeKind.ConfirmedByOther, ConfirmedByOtherMessage);
                }

                // E2/D-11: the patient's ApplicationUserId is the audit target user.
                // No patient name and no reason for visit in the summary.
                await _audit.RecordAsync(
                    actorUserId,
                    AuditAction.AppointmentConfirmed,
                    request.Patient.ApplicationUserId,
                    $"Confirmed request {request.TrackingReference} as appointment {appointmentId} " +
                    $"on {startTime.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}");

                if (tx is not null) await tx.CommitAsync();

                return new ConfirmOutcome(ConfirmOutcomeKind.Confirmed,
                    $"Request {request.TrackingReference} is confirmed for " +
                    $"{startTime.Value.ToString("ddd d MMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture)}.",
                    appointmentId);
            }
            catch
            {
                if (tx is not null)
                {
                    await tx.RollbackAsync();
                    _db.ChangeTracker.Clear();
                }
                else if (bookedAppointmentId is int aid)
                {
                    _db.ChangeTracker.Clear();
                    await CancelAppointmentAsync(aid);
                }

                throw;
            }
        }

        // Appointments are never deleted: the extra one is cancelled, which also frees the slot.
        private async Task CancelAppointmentAsync(int appointmentId)
        {
            var appointment = await _db.Appointments.FirstAsync(a => a.Id == appointmentId);
            appointment.Status = AppointmentStatuses.Cancelled;
            // A cancelled extra appointment never keeps a request link (task B2).
            appointment.AppointmentRequestId = null;
            await _db.SaveChangesAsync();
        }
    }
}
