using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediClinicTrack.Services
{
    public class BookingService
    {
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
                StartTime = startTime,
                EndTime = endTime,
                Status = AppointmentStatuses.Scheduled,
                CreatedAt = _clinicTime.GetUtcNow()
            };

            // OccupiedStartTime is generated by MySQL.
            // Do not assign it manually.

            _context.Appointments.Add(appointment);

            // Concurrent booking exception handling
            // will be implemented under Task 4.5.
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Appointment {AppointmentId} successfully " +
                "booked for practitioner {PractitionerId}.",
                appointment.Id,
                appointment.PractitionerId);

            return BookingResult.Succeeded(appointment.Id);
        }
    }
}
