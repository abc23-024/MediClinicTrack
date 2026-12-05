using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// US04 task 4.2: SlotService turns a practitioner's working hours into the day's slots.
// Each test gets its own in-memory database and a fixed clock, so "now" never depends
// on when the tests run. All names below are synthetic.
public class SlotServiceTests
{
    // A clock that always says the same time (in UTC, like the real one).
    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static readonly DateOnly Monday = new(2026, 12, 7);

    // A week before Monday, so no slot on Monday is in the past.
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static readonly (TimeSpan Start, TimeSpan End, int SlotMinutes) EightToFour =
        (TimeSpan.FromHours(8), TimeSpan.FromHours(16), 20);

    // One facility and one practitioner (both id 1) with the given Monday hours.
    private static (SlotService Service, ApplicationDbContext Db) Create(
        DateTimeOffset utcNow,
        bool practitionerActive = true,
        bool facilityActive = true,
        params (TimeSpan Start, TimeSpan End, int SlotMinutes)[] mondayHours)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = facilityActive });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = practitionerActive });

        if (mondayHours.Length == 0)
            mondayHours = new[] { EightToFour };

        foreach (var (start, end, slotMinutes) in mondayHours)
        {
            db.WorkingHours.Add(new WorkingHours
            {
                PractitionerId = 1,
                DayOfWeek = DayOfWeek.Monday,
                StartTime = start,
                EndTime = end,
                SlotLengthMinutes = slotMinutes
            });
        }
        db.SaveChanges();

        var service = new SlotService(db, NullLogger<SlotService>.Instance, new ClinicTime(new FixedTime(utcNow)));
        return (service, db);
    }

    private static Appointment MondayAppointment(int startHour, int startMinute, int endHour, int endMinute) => new()
    {
        PatientId = 1,
        PractitionerId = 1,
        StartTime = new DateTime(2026, 12, 7, startHour, startMinute, 0),
        EndTime = new DateTime(2026, 12, 7, endHour, endMinute, 0)
    };

    [Fact]
    public async Task EightToFour_With20MinuteSlots_Gives24FreeSlots()
    {
        var (service, _) = Create(LastWeek);

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.Equal(24, slots.Count);
        Assert.All(slots, s => Assert.Equal(SlotStatus.Free, s.Status));
        Assert.Equal(new DateTime(2026, 12, 7, 8, 0, 0), slots[0].StartTime);
        Assert.Equal(new DateTime(2026, 12, 7, 16, 0, 0), slots[^1].EndTime);
    }

    [Fact]
    public async Task BookedSlot_ShowsBookedWithAppointmentId()
    {
        var (service, db) = Create(LastWeek);
        var appointment = MondayAppointment(9, 0, 9, 20);
        db.Appointments.Add(appointment);
        db.SaveChanges();

        var slots = await service.GetDailySlotsAsync(1, Monday);

        var nineOClock = slots.Single(s => s.StartTime.TimeOfDay == TimeSpan.FromHours(9));
        Assert.Equal(SlotStatus.Booked, nineOClock.Status);
        Assert.Equal(appointment.Id, nineOClock.AppointmentId);
        Assert.Equal(23, (await service.GetFreeSlotsAsync(1, Monday)).Count);
    }

    [Fact]
    public async Task CancelledAppointment_FreesItsSlot()
    {
        var (service, db) = Create(LastWeek);
        var appointment = MondayAppointment(9, 0, 9, 20);
        appointment.Status = AppointmentStatuses.Cancelled;
        db.Appointments.Add(appointment);
        db.SaveChanges();

        Assert.Equal(24, (await service.GetFreeSlotsAsync(1, Monday)).Count);
    }

    [Fact]
    public async Task AppointmentSpanningTwoSlots_BlocksBoth()
    {
        var (service, db) = Create(LastWeek);
        db.Appointments.Add(MondayAppointment(9, 10, 9, 30)); // overlaps 09:00-09:20 and 09:20-09:40
        db.SaveChanges();

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.Equal(2, slots.Count(s => s.Status == SlotStatus.Booked));
    }

    [Fact]
    public async Task PastSlotsToday_AreUnavailable_UsingClinicTime()
    {
        // 08:05 UTC is 10:05 in the clinic (UTC+2), so the slots starting
        // 08:00, 08:20 ... 10:00 (7 of them) are already in the past.
        var (service, _) = Create(new DateTimeOffset(2026, 12, 7, 8, 5, 0, TimeSpan.Zero));

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.Equal(7, slots.Count(s => s.Status == SlotStatus.Unavailable));
        Assert.Equal(17, slots.Count(s => s.Status == SlotStatus.Free));
    }

    [Fact]
    public async Task InactivePractitioner_MakesEverySlotUnavailable()
    {
        var (service, _) = Create(LastWeek, practitionerActive: false);

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.NotEmpty(slots);
        Assert.All(slots, s => Assert.Equal(SlotStatus.Unavailable, s.Status));
    }

    [Fact]
    public async Task InactiveFacility_MakesEverySlotUnavailable()
    {
        var (service, _) = Create(LastWeek, facilityActive: false);

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.NotEmpty(slots);
        Assert.All(slots, s => Assert.Equal(SlotStatus.Unavailable, s.Status));
    }

    [Fact]
    public async Task OverlappingHoursRow_IsSkipped_AndTheValidRowIsKept()
    {
        var (service, _) = Create(LastWeek, true, true,
            (TimeSpan.FromHours(8), TimeSpan.FromHours(12), 20),
            (TimeSpan.FromHours(11), TimeSpan.FromHours(13), 20));

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.Equal(12, slots.Count); // only 08:00-12:00
        Assert.Equal(slots.Count, slots.Select(s => s.StartTime).Distinct().Count());
    }

    [Fact]
    public async Task SplitShift_GivesSlotsForBothPeriods()
    {
        var (service, _) = Create(LastWeek, true, true,
            (TimeSpan.FromHours(8), TimeSpan.FromHours(10), 30),
            (TimeSpan.FromHours(13), TimeSpan.FromHours(14), 30));

        var slots = await service.GetDailySlotsAsync(1, Monday);

        Assert.Equal(6, slots.Count); // 4 in the morning + 2 after lunch
    }

    [Fact]
    public async Task DayWithoutHours_OrUnknownPractitioner_GivesNoSlots()
    {
        var (service, _) = Create(LastWeek);

        Assert.Empty(await service.GetDailySlotsAsync(1, Monday.AddDays(1)));
        Assert.Empty(await service.GetDailySlotsAsync(99, Monday));
    }
}
