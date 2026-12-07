using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// US04 task 4.3: the daily schedule page (/Reception/Schedule) and its refresh URL.
// Only Receptionists may see it, because it shows patient names.
public class SchedulePageTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Reception/Schedule";
    private const string Data = "/Reception/Schedule/Data";

    private readonly TestAppFactory _factory;

    public SchedulePageTests(TestAppFactory factory) => _factory = factory;

    [Theory]
    [InlineData(Page)]
    [InlineData(Data)]
    [InlineData(Page + "?date=not-a-date")]
    public async Task Receptionist_GetsIn_AndPageIsNotCached(string url)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        foreach (var url in new[] { Page, Data })
        {
            var response = await client.GetAsync(url);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var client = TestUsers.CreateClient(_factory);

        foreach (var url in new[] { Page, Data })
        {
            var response = await client.GetAsync(url);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
    }

    [Fact]
    public async Task OpeningThePage_WritesOneAuditEntry_ButTheRefreshDoesNot()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var before = CountScheduleViewed();
        await client.GetAsync(Page);
        var afterPage = CountScheduleViewed();
        await client.GetAsync(Data);
        var afterRefresh = CountScheduleViewed();

        Assert.Equal(before + 1, afterPage);
        Assert.Equal(afterPage, afterRefresh);
    }

    private int CountScheduleViewed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditAction.ScheduleViewed);
    }
}

// What the board shows. Each test gets its own in-memory database and a fixed clock.
// All names are synthetic.
public class ScheduleServiceTests
{
    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    private static DateTime At(int hour, int minute) => new(2026, 12, 7, hour, minute, 0);

    // One facility, one practitioner working Monday 08:00-10:00 in 20-minute slots, one patient.
    private static (ScheduleService Service, ApplicationDbContext Db) Create(bool practitionerActive = true)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = practitionerActive });
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = 1,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(10),
            SlotLengthMinutes = 20
        });
        db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "test-user-1" });
        db.SaveChanges();

        var clock = new ClinicTime(new FixedTime(LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        return (new ScheduleService(db, slots, clock), db);
    }

    private static void Book(ApplicationDbContext db, int hour, int minute, string status = AppointmentStatuses.Scheduled)
    {
        db.Appointments.Add(new Appointment
        {
            PatientId = 1,
            PractitionerId = 1,
            StartTime = At(hour, minute),
            EndTime = At(hour, minute).AddMinutes(20),
            Status = status
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task BookedSlot_ShowsThePatientName()
    {
        var (service, db) = Create();
        Book(db, 9, 0);

        var board = await service.GetBoardAsync(Monday);

        var cell = board.Facilities.Single().Columns.Single().Cells[At(9, 0)];
        Assert.Equal(CellState.Booked, cell.State);
        Assert.Equal("Test Patient One", cell.PatientName);
        Assert.Equal(1, board.BookedCount);
        Assert.Equal(5, board.FreeCount);
    }

    [Fact]
    public async Task CancelledAppointment_LeavesTheSlotFree_AndHidesTheName()
    {
        var (service, db) = Create();
        Book(db, 9, 0, AppointmentStatuses.Cancelled);

        var board = await service.GetBoardAsync(Monday);

        var cell = board.Facilities.Single().Columns.Single().Cells[At(9, 0)];
        Assert.Equal(CellState.Free, cell.State);
        Assert.Null(cell.PatientName);
    }

    [Fact]
    public async Task InactivePractitioner_WithNoBookings_IsNotShown()
    {
        var (service, _) = Create(practitionerActive: false);

        var board = await service.GetBoardAsync(Monday);

        Assert.Empty(board.Facilities);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-date")]
    [InlineData("1999-01-01")]
    public void BadDate_FallsBackToToday(string? value)
    {
        var (service, _) = Create();

        Assert.Equal(service.Today(), service.ParseDateOrToday(value));
    }

    [Fact]
    public void ValidDate_IsUsed()
    {
        var (service, _) = Create();

        Assert.Equal(Monday, service.ParseDateOrToday("2026-12-07"));
    }
}
