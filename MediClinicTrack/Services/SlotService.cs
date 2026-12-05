using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

public class SlotService
{
    private readonly ApplicationDbContext _db;

    public SlotService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<List<ScheduleSlot>> GetDailySlotsAsync(
        int practitionerId,
        DateOnly date)
    {
        var slots = new List<ScheduleSlot>();

        var practitioner = await _db.Practitioners
            .AsNoTracking()
            .Include(p => p.Facility)
            .FirstOrDefaultAsync(p => p.Id == practitionerId);

        if (practitioner == null ||
            practitioner.Facility == null)
        {
            return slots;
        }

        var workingHours = await _db.WorkingHours
            .AsNoTracking()
            .Where(w =>
                w.PractitionerId == practitionerId &&
                w.DayOfWeek == date.DayOfWeek)
            .OrderBy(w => w.StartTime)
            .ToListAsync();

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var appointments = await _db.Appointments
            .AsNoTracking()
            .Where(a =>
                a.PractitionerId == practitionerId &&
                a.StartTime < dayEnd &&
                a.EndTime > dayStart)
            .ToListAsync();

        // Invalid or overlapping working-hour periods
        // must not produce conflicting booking slots.
        for (int i = 0; i < workingHours.Count; i++)
        {
            var hours = workingHours[i];

            if (hours.SlotLengthMinutes <= 0 ||
                hours.SlotLengthMinutes > 1440 ||
                hours.StartTime < TimeSpan.Zero ||
                hours.EndTime > TimeSpan.FromDays(1) ||
                hours.EndTime <= hours.StartTime)
            {
                return new List<ScheduleSlot>();
            }

            if (i > 0 &&
                hours.StartTime < workingHours[i - 1].EndTime)
            {
                return new List<ScheduleSlot>();
            }
        }

        foreach (var hours in workingHours)
        {
            var start = dayStart.Add(hours.StartTime);
            var end = dayStart.Add(hours.EndTime);

            var duration = TimeSpan.FromMinutes(
                hours.SlotLengthMinutes);

            while (end - start >= duration)
            {
                var slotEnd = start.Add(duration);

                var conflict = appointments.FirstOrDefault(a =>
                    a.StartTime < slotEnd &&
                    a.EndTime > start);

                var status = SlotStatus.Free;

                if (conflict != null)
                {
                    status = SlotStatus.Booked;
                }
                else if (!practitioner.IsActive ||
                         !practitioner.Facility.IsActive)
                {
                    status = SlotStatus.Unavailable;
                }

                slots.Add(new ScheduleSlot(
                    practitioner.Id,
                    practitioner.FacilityId,
                    start,
                    slotEnd,
                    status,
                    conflict?.Id));

                start = slotEnd;
            }
        }

        return slots.OrderBy(s => s.StartTime).ToList();
    }

    public async Task<List<ScheduleSlot>> GetFreeSlotsAsync(
        int practitionerId,
        DateOnly date)
    {
        var slots = await GetDailySlotsAsync(
            practitionerId, date);

        return slots
            .Where(s => s.Status == SlotStatus.Free)
            .ToList();
    }
}
