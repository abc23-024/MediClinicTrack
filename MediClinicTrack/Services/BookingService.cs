using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace MediClinicTrack.Services
{
    public class BookingService
    {
        // US04 Task 4.5: MySQL duplicate-key error code.
        private const int DuplicateKeyErrorNumber = 1062;

        // US04 Task 4.5: Appointment booking unique index.
        private const string BookingUniqueIndexName =
            "UX_Appointments_Practitioner_OccupiedStartTime";

        private readonly ApplicationDbContext _context;
        private readonly SlotService _slotService;
        private readonly ClinicTime _clinicTime;
        private readonly ILogger<BookingService> _logger;

        public BookingService(
            ApplicationDbContext context,
            SlotService slotService,
            ClinicTime clinicTime,
            ILogger<BookingService> logger)
        {
            _context = context;
            _slotService = slotService;
            _clinicTime = clinicTime;
            _logger = logger;
        }

        public async Task<BookingResult> BookAppointmentAsync(
            BookingRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            // 1. Validate booking inputs.
            if (request.PatientId <= 0)
            {
                return BookingResult.Failed(
                    "A valid patient must be selected.");
            }

            if (request.PractitionerId <= 0)
            {
                return BookingResult.Failed(
                    "A valid practitioner must be selected.");
            }

            if (request.FacilityId <= 0)
            {
                return BookingResult.Failed(
                    "A valid facility must be selected.");
            }

            if (request.StartTime == default)
            {
                return BookingResult.Failed(
                    "A valid appointment date and time is required.");
            }

            // Appointment times must represent clinic local time.
            if (request.StartTime.Kind != DateTimeKind.Unspecified)
            {
                return BookingResult.Failed(
                    "Appointment time must be supplied as " +
                    "clinic local time without a UTC offset.");
            }

            DateTime startTime = request.StartTime;

            // 2. Reject past appointments using ClinicTime.
            if (startTime < _clinicTime.GetLocalNow())
            {
                return BookingResult.Failed(
                    "Appointments cannot be booked in the past.");
            }

            // 3. Confirm that the patient exists.
            bool patientExists = await _context.Patients
                .AsNoTracking()
                .AnyAsync(
                    p => p.Id == request.PatientId,
                    cancellationToken);

            if (!patientExists)
            {
                return BookingResult.Failed(
                    "The selected patient does not exist.");
            }

            // A3: Validate the originating appointment request.
            if (request.AppointmentRequestId.HasValue)
            {
                if (request.AppointmentRequestId.Value <= 0)
                {
                    return BookingResult.Failed(
                        "Invalid appointment request.");
                }

                var originatingRequest = await _context.AppointmentRequests
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        r => r.Id == request.AppointmentRequestId.Value,
                        cancellationToken);

                if (originatingRequest == null)
                {
                    return BookingResult.Failed(
                        "The appointment request does not exist.");
                }

                if (originatingRequest.PatientId != request.PatientId)
                {
                    return BookingResult.Failed(
                        "The appointment request does not belong " +
                        "to the selected patient.");
                }

                if (originatingRequest.FacilityId != request.FacilityId)
                {
                    return BookingResult.Failed(
                        "The appointment request belongs to a different facility.");
                }

                if (originatingRequest.Status !=
                    AppointmentRequestStatuses.Pending)
                {
                    return BookingResult.Failed(
                        "Only pending appointment requests can be confirmed.");
                }
            }


            // 4. Retrieve the practitioner's daily schedule.
            // SlotService validates practitioner and facility
            // activity, working hours and slot duration.
            var slots = await _slotService.GetDailySlotsAsync(
                request.PractitionerId,
                DateOnly.FromDateTime(startTime));

            // 5. Locate the exact requested slot.
            var selectedSlot = slots.FirstOrDefault(s =>
                s.PractitionerId == request.PractitionerId &&
                s.FacilityId == request.FacilityId &&
                s.StartTime == startTime);

            if (selectedSlot == null)
            {
                return BookingResult.Failed(
                    "The selected time is not a valid slot " +
                    "for this practitioner and facility.");
            }

            // Determine appointment duration on the server.
            DateTime endTime = selectedSlot.EndTime;

            if (endTime <= startTime)
            {
                _logger.LogWarning(
                    "Invalid slot duration for practitioner " +
                    "{PractitionerId} at {StartTime}.",
                    request.PractitionerId,
                    startTime);

                return BookingResult.Failed(
                    "The selected slot has an invalid duration.");
            }

            // 6. Detect overlapping appointments.
            // Cancelled appointments do not occupy slots.
            var conflictingAppointment = await _context.Appointments
                .AsNoTracking()
                .Where(a =>
                    a.PractitionerId == request.PractitionerId &&
                    a.Status != AppointmentStatuses.Cancelled &&
                    a.StartTime < endTime &&
                    a.EndTime > startTime)
                .OrderBy(a => a.StartTime)
                .ThenBy(a => a.Id)
                .Select(a => new
                {
                    a.Id,
                    a.StartTime,
                    a.EndTime
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (conflictingAppointment != null)
            {
                _logger.LogWarning(
                    "Booking overlap detected for practitioner " +
                    "{PractitionerId}. Conflicting appointment: " +
                    "{AppointmentId}.",
                    request.PractitionerId,
                    conflictingAppointment.Id);

                return BookingResult.Conflict(
                    conflictingAppointment.Id,
                    conflictingAppointment.StartTime,
                    conflictingAppointment.EndTime);
            }

            // 7. Ensure that the selected slot is available.

            // US04 Task 4.5: Return a specific result
            // when the slot is already occupied.
            if (selectedSlot.Status == SlotStatus.Booked)
            {
                return BookingResult.SlotTaken();
            }

            if (selectedSlot.Status != SlotStatus.Free)
            {
                return BookingResult.Failed(
                    "The selected slot is no longer available.");
            }

            // Recheck the time immediately before saving.
            if (startTime < _clinicTime.GetLocalNow())
            {
                return BookingResult.Failed(
                    "The selected appointment time has passed.");
            }

            
            // 8. Create the appointment.
            var appointment = new Appointment
            {
                PatientId = request.PatientId,
                PractitionerId = request.PractitionerId,
                // A3: Persist the originating appointment request ID.
                AppointmentRequestId = request.AppointmentRequestId,
                StartTime = startTime,
                EndTime = endTime,
                Status = AppointmentStatuses.Scheduled,
                CreatedAt = _clinicTime.GetUtcNow()
            };


            // OccupiedStartTime is generated by MySQL.
            // Do not assign it manually.
            _context.Appointments.Add(appointment);

            // 9. Save the appointment and handle concurrent bookings.
            // US04 Task 4.5.
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
                when (IsBookingUniqueConstraintViolation(ex))
            {
                // Remove the unsuccessful appointment from
                // EF Core's change tracker to prevent it from
                // being submitted again during a later save.
                _context.Entry(appointment).State =
                    EntityState.Detached;

                _logger.LogWarning(
                    "Concurrent booking conflict detected for " +
                    "practitioner {PractitionerId} at {StartTime}.",
                    request.PractitionerId,
                    startTime);

                return BookingResult.SlotTaken();
            }

            // 10. Return the successful booking result.
            _logger.LogInformation(
                "Appointment {AppointmentId} successfully " +
                "booked for practitioner {PractitionerId}.",
                appointment.Id,
                appointment.PractitionerId);

            return BookingResult.Succeeded(appointment.Id);
        }

        // US04 Task 4.5: Identify the specific MySQL
        // unique-index violation associated with booking.
        private static bool IsBookingUniqueConstraintViolation(
            DbUpdateException exception)
        {
            Exception? current = exception.InnerException;

            while (current != null)
            {
                if (current is MySqlException mysqlException)
                {
                    return mysqlException.Number ==
                               DuplicateKeyErrorNumber &&
                           mysqlException.Message.Contains(
                               BookingUniqueIndexName,
                               StringComparison.OrdinalIgnoreCase);
                }

                current = current.InnerException;
            }

            return false;
        }
    }
}
