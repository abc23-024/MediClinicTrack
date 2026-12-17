using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services
{
    public sealed class AppointmentCancellationService
    {
        private readonly ApplicationDbContext _context;

        private readonly ClinicTime _clinicTime;

        private readonly ILogger<AppointmentCancellationService> _logger;

        public AppointmentCancellationService(
            ApplicationDbContext context,
            ClinicTime clinicTime,
            ILogger<AppointmentCancellationService> logger)
        {
            _context = context;
            _clinicTime = clinicTime;
            _logger = logger;
        }

        public async Task<CancellationResult> CancelAsync(
            int appointmentId,
            string? reason,
            string actorUserId,
            CancellationToken cancellationToken = default)
        {
            // 1. Validate input.
            if (appointmentId <= 0)
            {
                return CancellationResult.Failed(
                    "Invalid appointment.");
            }

            if (string.IsNullOrWhiteSpace(actorUserId))
            {
                return CancellationResult.Failed(
                    "An authenticated user is required.");
            }

            reason = reason?.Trim();

            if (string.IsNullOrWhiteSpace(reason))
            {
                return CancellationResult.Failed(
                    "A cancellation reason is required.");
            }

            if (!CancellationReasons.All.Contains(reason))
                return CancellationResult.Failed("Choose a valid cancellation reason.");

            // Read without tracking: the conditional update is the cancellation-only guard.
            var appointment = await _context.Appointments.AsNoTracking()
                .Include(a => a.AppointmentRequest).Include(a => a.Patient)
                .SingleOrDefaultAsync(a => a.Id == appointmentId, cancellationToken);
            if (appointment is null) return CancellationResult.Missing();
            if (appointment.Status != AppointmentStatuses.Scheduled)
                return CancellationResult.Failed("Only scheduled appointments can be cancelled.");
            if (appointment.StartTime <= _clinicTime.GetLocalNow())
                return CancellationResult.Failed("An appointment that has already started cannot be cancelled.");

            var request = appointment.AppointmentRequest;
            if (request is not null && (request.PatientId != appointment.PatientId ||
                request.Status != AppointmentRequestStatuses.Confirmed))
                return CancellationResult.Failed("The linked request is no longer eligible for cancellation.");

            // MySQL: the guarded UPDATE locks the appointment row until commit. The loser
            // updates zero rows. Request, follow-up reopening and audit changes share
            // the same transaction.
            // In-memory HTTP tests have no relational transactions or ExecuteUpdate support.
            await using var tx = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(cancellationToken) : null;
            try
            {
                var now = _clinicTime.GetLocalNow();
                if (tx is not null)
                {
                    var changed = await _context.Appointments
                        .Where(a => a.Id == appointmentId && a.Status == AppointmentStatuses.Scheduled
                            && a.StartTime > now && a.AppointmentRequestId == appointment.AppointmentRequestId)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(a => a.Status, AppointmentStatuses.Cancelled)
                            .SetProperty(a => a.CancellationReason, reason), cancellationToken);
                    if (changed != 1) return CancellationResult.ConcurrentChange();
                }
                else
                {
                    var tracked = await _context.Appointments.SingleAsync(a => a.Id == appointmentId, cancellationToken);
                    if (tracked.Status != AppointmentStatuses.Scheduled || tracked.StartTime <= now)
                        return CancellationResult.ConcurrentChange();
                    tracked.Status = AppointmentStatuses.Cancelled;
                    tracked.CancellationReason = reason;
                }

                if (request is not null)
                {
                    if (tx is not null)
                    {
                        var changed = await _context.AppointmentRequests
                            .Where(r => r.Id == request.Id && r.PatientId == appointment.PatientId
                                && r.Status == AppointmentRequestStatuses.Confirmed)
                            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status,
                                AppointmentRequestStatuses.Cancelled), cancellationToken);
                        if (changed != 1) return CancellationResult.ConcurrentChange();
                    }
                    else
                    {
                        var tracked = await _context.AppointmentRequests.SingleAsync(r => r.Id == request.Id, cancellationToken);
                        tracked.Status = AppointmentRequestStatuses.Cancelled;
                    }
                }

                // C3: Reopen a follow-up when its booked appointment is cancelled.
                // Preserve the original attended appointment, due date and note.
                // The cancelled appointment remains in the appointment history.
                if (tx is not null)
                {
                    // MySQL: this update joins the existing cancellation transaction.
                    await _context.FollowUps
                        .Where(f =>
                            f.BookedAppointmentId == appointmentId &&
                            f.Status == FollowUpStatuses.Booked)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(f => f.Status, FollowUpStatuses.Open)
                            .SetProperty(f => f.BookedAppointmentId, (int?)null),
                            cancellationToken);
                }
                else
                {
                    // In-memory test provider does not support ExecuteUpdate.
                    var followUp = await _context.FollowUps
                        .SingleOrDefaultAsync(f =>
                            f.BookedAppointmentId == appointmentId &&
                            f.Status == FollowUpStatuses.Booked,
                            cancellationToken);

                    if (followUp is not null)
                    {
                        followUp.Status = FollowUpStatuses.Open;
                        followUp.BookedAppointmentId = null;
                    }
                }

                _context.AuditEntries.Add(new AuditEntry
                {
                    ActorUserId = actorUserId,
                    TargetUserId = appointment.Patient.ApplicationUserId,
                    Action = AuditAction.AppointmentCancelled,
                    Summary = $"Appointment #{appointment.Id} cancelled.",
                    OccurredAt = _clinicTime.GetUtcNow()
                });
                await _context.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return CancellationResult.ConcurrentChange();
            }
            _logger.LogInformation("Appointment {AppointmentId} cancelled successfully.", appointmentId);
            return CancellationResult.Succeeded();
        }
    }
}
