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

            if (reason.Length > 200)
            {
                return CancellationResult.Failed(
                    "The cancellation reason cannot exceed " +
                    "200 characters.");
            }

            // 2. Retrieve the appointment and associated request.
            var appointment = await _context.Appointments
                .Include(a => a.AppointmentRequest)
                .Include(a => a.Patient)
                .SingleOrDefaultAsync(
                    a => a.Id == appointmentId,
                    cancellationToken);

            if (appointment == null)
            {
                return CancellationResult.Missing();
            }

            // 3. Only scheduled appointments may be cancelled.
            if (appointment.Status != AppointmentStatuses.Scheduled)
            {
                return CancellationResult.Failed(
                    "Only scheduled appointments can be cancelled.");
            }

            // 4. Do not cancel appointments that have already started.
            if (appointment.StartTime <= _clinicTime.GetLocalNow())
            {
                return CancellationResult.Failed(
                    "An appointment that has already started " +
                    "cannot be cancelled.");
            }

            // 5. Verify the originating request.
            var request = appointment.AppointmentRequest;

            if (request == null)
            {
                return CancellationResult.Failed(
                    "The appointment is not linked to an " +
                    "appointment request.");
            }

            if (request.PatientId != appointment.PatientId)
            {
                _logger.LogError(
                    "Patient mismatch for appointment {AppointmentId}.",
                    appointmentId);

                return CancellationResult.Failed(
                    "The appointment could not be cancelled " +
                    "because its request information is inconsistent.");
            }

            if (request.Status != AppointmentRequestStatuses.Confirmed)
            {
                return CancellationResult.Failed(
                    "Only confirmed appointment requests " +
                    "can be cancelled.");
            }

            // 6. Update both records.
            appointment.Status = AppointmentStatuses.Cancelled;

            appointment.CancellationReason = reason;

            request.Status = AppointmentRequestStatuses.Cancelled;

            // 7. Record the audit entry.
            _context.AuditEntries.Add(new AuditEntry
            {
                ActorUserId = actorUserId,

                TargetUserId = appointment.Patient.ApplicationUserId,

                Action = AuditAction.AppointmentCancelled,

                Summary =
                    $"Appointment #{appointment.Id} cancelled.",

                OccurredAt = _clinicTime.GetUtcNow()
            });

            // 8. Persist all changes atomically.
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // This service should be called using a request-scoped
                // DbContext with no unrelated pending changes.
                _context.ChangeTracker.Clear();

                _logger.LogWarning(
                    "Concurrent cancellation or status change " +
                    "detected for appointment {AppointmentId}.",
                    appointmentId);

                return CancellationResult.ConcurrentChange();
            }

            _logger.LogInformation(
                "Appointment {AppointmentId} cancelled successfully.",
                appointmentId);

            return CancellationResult.Succeeded();
        }
    }
}