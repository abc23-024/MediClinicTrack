using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// US04 task 4.6: BookingService.BookAppointmentAsync, tested directly (no web pages).
// Each test gets its own in-memory database and a fixed clock, so "now" never depends
// on when the tests run. The real-MySQL race tests live in BookingConcurrencyTests.cs.
// All names and numbers below are synthetic.
public class BookingServiceTests
{
    // A clock that always says the same time (in UTC, like the real one).
    // ClinicTime adds 2 hours to it to get Botswana clinic time.
    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    // Monday 7 Dec 2026 (clinic local time, DateTimeKind.Unspecified).
    private static DateTime Monday(int hour, int minute) => new(2026, 12, 7, hour, minute, 0);

    // Tuesday 1 Dec 2026, 06:00 UTC = 08:00 clinic time. Everything on Monday 7 Dec is in the future.
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private const int ClinicId = 1;
    private const int OtherClinicId = 2;
    private const int PractitionerId = 1;
    private const int PatientId = 1;

    // One fresh in-memory database per test. Keep the name so a second context
    // can read back what was really saved.
    private sealed class TestSetup
    {
        public required string DatabaseName { get; init; }
        public required ApplicationDbContext Db { get; init; }
        public required BookingService Service { get; init; }

        public ApplicationDbContext NewContext() => NewDb(DatabaseName);
    }

    private static ApplicationDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(name)
            .Options);

    // Two active clinics, one practitioner at clinic 1 working Monday 08:00-16:00,
    // and one patient.
    private static TestSetup Create(
        int slotMinutes = 20,
        DateTimeOffset? utcNow = null,
        bool practitionerActive = true,
        bool facilityActive = true)
    {
        var name = Guid.NewGuid().ToString();
        var db = NewDb(name);

        db.Users.Add(new ApplicationUser { Id = "test-user-1", UserName = "test.patient.1", IsActive = true });
        db.Facilities.Add(new Facility { Id = ClinicId, Name = "Test Clinic", Location = "Test Town", IsActive = facilityActive });
        db.Facilities.Add(new Facility { Id = OtherClinicId, Name = "Other Test Clinic", Location = "Other Town", IsActive = true });
        db.Practitioners.Add(new Practitioner
        {
            Id = PractitionerId,
            FullName = "Test Practitioner",
            FacilityId = ClinicId,
            IsActive = practitionerActive
        });
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = PractitionerId,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(16),
            SlotLengthMinutes = slotMinutes
        });
        db.Patients.Add(new Patient
        {
            Id = PatientId,
            FullName = "Test Patient One",
            IdType = "Omang",
            IdNumber = "TEST0001",
            ApplicationUserId = "test-user-1"
        });
        db.SaveChanges();

        var clock = new ClinicTime(new FixedTime(utcNow ?? LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        var service = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);

        return new TestSetup { DatabaseName = name, Db = db, Service = service };
    }

    private static BookingRequest Request(DateTime start) => new()
    {
        PatientId = PatientId,
        PractitionerId = PractitionerId,
        FacilityId = ClinicId,
        StartTime = start
    };

    // Puts an existing appointment straight into the database (not through the service).
    private static int AddExisting(TestSetup setup, DateTime start, DateTime end, string status)
    {
        var appointment = new Appointment
        {
            PatientId = PatientId,
            PractitionerId = PractitionerId,
            StartTime = start,
            EndTime = end,
            Status = status
        };
        setup.Db.Appointments.Add(appointment);
        setup.Db.SaveChanges();
        return appointment.Id;
    }

    private static async Task AssertNothingSaved(TestSetup setup, int expectedCount = 0)
    {
        await using var check = setup.NewContext();
        Assert.Equal(expectedCount, await check.Appointments.CountAsync());
    }

    private static async Task AssertFailedAndNothingSaved(TestSetup setup, BookingResult result)
    {
        Assert.False(result.Success);
        Assert.False(result.IsSlotTaken);
        Assert.Null(result.AppointmentId);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        await AssertNothingSaved(setup);
    }

    // ---------- Happy path ----------

    [Fact]
    public async Task FreeSlot_BooksOneScheduledAppointment_WithTheSlotsStartAndEnd()
    {
        // 30-minute slots, so the end time can only be right if it comes from the
        // practitioner's slot length and not from a default of 20.
        var setup = Create(slotMinutes: 30);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 30)));

        Assert.True(result.Success, result.Message);
        Assert.False(result.IsSlotTaken);
        Assert.NotNull(result.AppointmentId);

        await using var check = setup.NewContext();
        var saved = await check.Appointments.SingleAsync();
        Assert.Equal(result.AppointmentId, saved.Id);
        Assert.Equal(PatientId, saved.PatientId);
        Assert.Equal(PractitionerId, saved.PractitionerId);
        Assert.Equal(Monday(9, 30), saved.StartTime);
        Assert.Equal(Monday(10, 0), saved.EndTime);
        Assert.Equal(AppointmentStatuses.Scheduled, saved.Status);
    }

    // ---------- Overlaps ----------

    [Fact]
    public async Task OverlapsScheduledAppointment_ReturnsConflictNamingIt_AndSavesNothing()
    {
        var setup = Create();
        // An existing appointment that runs into the 09:00 slot.
        var existingId = AddExisting(setup, Monday(8, 50), Monday(9, 10), AppointmentStatuses.Scheduled);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        Assert.False(result.Success);
        Assert.True(result.IsSlotTaken);
        Assert.Null(result.AppointmentId);
        Assert.Equal(existingId, result.ConflictingAppointmentId);
        Assert.Equal(Monday(8, 50), result.ConflictStartTime);
        Assert.Equal(Monday(9, 10), result.ConflictEndTime);
        Assert.Contains($"#{existingId}", result.Message);
        Assert.Contains("08:50", result.Message);
        Assert.Contains("09:10", result.Message);

        await AssertNothingSaved(setup, expectedCount: 1); // only the existing one
    }

    [Theory]
    [InlineData(AppointmentStatuses.Completed)]
    [InlineData(AppointmentStatuses.Missed)]
    public async Task CompletedOrMissedAppointment_StillBlocksTheSlot(string status)
    {
        var setup = Create();
        var existingId = AddExisting(setup, Monday(9, 0), Monday(9, 20), status);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        Assert.False(result.Success);
        Assert.True(result.IsSlotTaken);
        Assert.Equal(existingId, result.ConflictingAppointmentId);
        await AssertNothingSaved(setup, expectedCount: 1);
    }

    [Fact]
    public async Task CancelledAppointment_DoesNotBlock_SlotCanBeBooked()
    {
        var setup = Create();
        AddExisting(setup, Monday(9, 0), Monday(9, 20), AppointmentStatuses.Cancelled);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        Assert.True(result.Success, result.Message);
        await using var check = setup.NewContext();
        var newOne = await check.Appointments.SingleAsync(a => a.Id == result.AppointmentId);
        Assert.Equal(AppointmentStatuses.Scheduled, newOne.Status);
        Assert.Equal(2, await check.Appointments.CountAsync());
    }

    // ---------- Not a real slot ----------

    [Fact]
    public async Task OffGridTime_FailsAsNotAValidSlot()
    {
        // Slots are 09:00, 09:20, ... so 09:07 is not one of them.
        var setup = Create(slotMinutes: 20);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 7)));

        await AssertFailedAndNothingSaved(setup, result);
        Assert.Contains("not a valid slot", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DayWithNoWorkingHours_Fails()
    {
        var setup = Create();
        var tuesday = new DateTime(2026, 12, 8, 9, 0, 0); // practitioner only works Mondays

        var result = await setup.Service.BookAppointmentAsync(Request(tuesday));

        await AssertFailedAndNothingSaved(setup, result);
    }

    // ---------- Time rules ----------

    [Fact]
    public async Task TimeInThePast_InClinicTime_Fails()
    {
        // 07:30 UTC = 09:30 clinic time. 09:00 is still "later" than 07:30 if you
        // forget the +2 hours, so this only passes if clinic time is used.
        var setup = Create(utcNow: new DateTimeOffset(2026, 12, 7, 7, 30, 0, TimeSpan.Zero));

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        await AssertFailedAndNothingSaved(setup, result);
        Assert.Contains("past", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UtcStartTime_Fails_MustBeClinicLocalTime()
    {
        var setup = Create();
        var utcStart = DateTime.SpecifyKind(Monday(9, 0), DateTimeKind.Utc);

        var result = await setup.Service.BookAppointmentAsync(Request(utcStart));

        await AssertFailedAndNothingSaved(setup, result);
        Assert.Contains("local time", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Practitioner / facility ----------

    [Fact]
    public async Task InactivePractitioner_Fails()
    {
        var setup = Create(practitionerActive: false);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        await AssertFailedAndNothingSaved(setup, result);
    }

    [Fact]
    public async Task InactiveFacility_Fails()
    {
        var setup = Create(facilityActive: false);

        var result = await setup.Service.BookAppointmentAsync(Request(Monday(9, 0)));

        await AssertFailedAndNothingSaved(setup, result);
    }

    [Fact]
    public async Task PractitionerAtADifferentFacility_Fails()
    {
        var setup = Create();
        var request = Request(Monday(9, 0));
        request.FacilityId = OtherClinicId; // active, but the practitioner works at clinic 1

        var result = await setup.Service.BookAppointmentAsync(request);

        await AssertFailedAndNothingSaved(setup, result);
    }

    // ---------- Bad ids ----------

    [Fact]
    public async Task UnknownPatient_Fails()
    {
        var setup = Create();
        var request = Request(Monday(9, 0));
        request.PatientId = 999;

        var result = await setup.Service.BookAppointmentAsync(request);

        await AssertFailedAndNothingSaved(setup, result);
        Assert.Contains("patient", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, PractitionerId, ClinicId)]
    [InlineData(PatientId, 0, ClinicId)]
    [InlineData(PatientId, PractitionerId, 0)]
    public async Task ZeroId_Fails(int patientId, int practitionerId, int facilityId)
    {
        var setup = Create();
        var request = new BookingRequest
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            FacilityId = facilityId,
            StartTime = Monday(9, 0)
        };

        var result = await setup.Service.BookAppointmentAsync(request);

        await AssertFailedAndNothingSaved(setup, result);
    }
}
