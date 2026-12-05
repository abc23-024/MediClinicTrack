
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediClinicTrack.Services
{
    public class SlotService
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<SlotService> _logger;
        private readonly ClinicTime _clinicTime;

        public SlotService(
            ApplicationDbContext context,
            ILogger<SlotService> logger,
            ClinicTime clinicTime)
        {
            _context = context;
            _logger = logger;
            _clinicTime = clinicTime;
        }

        public async Task<List<ScheduleSlot>> GetDailySlotsAsync(
            int practitionerId,
            DateOnly date)
        {
            var slots = new List<ScheduleSlot>();

            // Retrieve the practitioner and associated facility.
            var practitioner = await _context.Practitioners
                .AsNoTracking()
                .Include(p => p.Facility)
                .FirstOrDefaultAsync(p => p.Id == practitionerId);

            if (practitioner == null)
            {
                return slots;
            }

            // Retrieve working hours for the selected day.
            var workingHours = await _context.WorkingHours
                .AsNoTracking()
                .Where(w =>
                    w.PractitionerId == practitionerId &&
                    w.DayOfWeek == date.DayOfWeek)
                .OrderBy(w => w.StartTime)
                .ThenBy(w => w.Id)
                .ToListAsync();

            if (workingHours.Count == 0)
            {
                return slots;
            }

            // Appointment StartTime and EndTime are stored
            // as clinic local time (Botswana, UTC+2).
            // CreatedAt is stored in UTC for auditing.
            // Booking validation must use the same convention.

            var dayStart = date.ToDateTime(TimeOnly.MinValue);
            var dayEnd = dayStart.AddDays(1);

            var now = _clinicTime.GetLocalNow();

            
        // Retrieve appointments that still occupy a booking slot.
        // Cancelled appointments must not block availability.
        var appointments = await _context.Appointments
            .AsNoTracking()
            .Where(a =>
                a.PractitionerId == practitionerId &&
                a.Status != AppointmentStatuses.Cancelled &&
                a.StartTime < dayEnd &&
                a.EndTime > dayStart)
            .OrderBy(a => a.StartTime)
            .ToListAsync();


            // Check whether the practitioner and facility
            // are available for booking.
            bool isAvailable =
                practitioner.IsActive &&
                practitioner.Facility != null &&
                practitioner.Facility.IsActive;

            TimeSpan? previousEndTime = null;

            foreach (var hours in workingHours)
            {
                // Validate the individual working-hours record.
                if (hours.StartTime < TimeSpan.Zero ||
                    hours.EndTime > TimeSpan.FromDays(1) ||
                    hours.StartTime >= hours.EndTime ||
                    hours.SlotLengthMinutes <= 0)
                {
                    _logger.LogWarning(
                        "Invalid working hours record {WorkingHoursId} " +
                        "for practitioner {PractitionerId} on {Date} " +
                        "({DayOfWeek}). Start: {StartTime}, " +
                        "End: {EndTime}, Slot length: {SlotLength}. " +
                        "The record has been skipped.",
                        hours.Id,
                        practitionerId,
                        date,
                        date.DayOfWeek,
                        hours.StartTime,
                        hours.EndTime,
                        hours.SlotLengthMinutes);

                    continue;
                }

                // Reject overlapping working-hours records
                // without discarding valid shifts.
                if (previousEndTime.HasValue &&
                    hours.StartTime < previousEndTime.Value)
                {
                    _logger.LogWarning(
                        "Overlapping working hours record " +
                        "{WorkingHoursId} for practitioner " +
                        "{PractitionerId} on {Date} ({DayOfWeek}). " +
                        "The overlapping record has been skipped.",
                        hours.Id,
                        practitionerId,
                        date,
                        date.DayOfWeek);

                    continue;
                }

                var slotDuration =
                    TimeSpan.FromMinutes(hours.SlotLengthMinutes);

                var shiftDuration =
                    hours.EndTime - hours.StartTime;

                // Do not generate a partial appointment slot.
                if (slotDuration > shiftDuration)
                {
                    _logger.LogWarning(
                        "Working hours record {WorkingHoursId} " +
                        "for practitioner {PractitionerId} on {Date} " +
                        "is shorter than the configured slot duration.",
                        hours.Id,
                        practitionerId,
                        date);

                    continue;
                }

                var shiftStart = dayStart.Add(hours.StartTime);
                var shiftEnd = dayStart.Add(hours.EndTime);

                var start = shiftStart;

                while (shiftEnd - start >= slotDuration)
                {
                    var slotEnd = start.Add(slotDuration);

                    // Preserve the existing overlap detection logic.
                    var appointment = appointments
                        .FirstOrDefault(a =>
                            a.StartTime < slotEnd &&
                            a.EndTime > start);

                    SlotStatus status;

                    if (appointment != null)
                    {
                        // Preserve existing bookings, including
                        // historical appointments.
                        status = SlotStatus.Booked;
                    }
                    else if (!isAvailable || start < now)
                    {
                        // Past slots and inactive practitioners
                        // or facilities cannot be booked.
                        status = SlotStatus.Unavailable;
                    }
                    else
                    {
                        status = SlotStatus.Free;
                    }

                    slots.Add(new ScheduleSlot(
                        practitioner.Id,
                        practitioner.FacilityId,
                        start,
                        slotEnd,
                        status,
                        appointment?.Id));

                    start = slotEnd;
                }

                // Only accepted working-hours records affect
                // subsequent overlap validation.
                previousEndTime = hours.EndTime;
            }

            return slots;
        }

        public async Task<List<ScheduleSlot>> GetFreeSlotsAsync(
            int practitionerId,
            DateOnly date)
        {
            var slots = await GetDailySlotsAsync(
                practitionerId,
                date);

            return slots
                .Where(s => s.Status == SlotStatus.Free)
                .ToList();
        }
    }
}
