using System.Net;
using System.Text.RegularExpressions;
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

    // ---- S2 UI polish: collapsible facility cards ----

    [Theory]
    [InlineData(Page)]
    [InlineData(Data)]   // the 5-second refresh must return the same cards
    public async Task Board_RendersOneDetailsCardPerFacility_WithFacilityId_AndOpenByDefault(string url)
    {
        var (date, a, b) = SeedTwoFacilities();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{url}?date={date:yyyy-MM-dd}");

        var details = Regex.Matches(html, "<details\\b[^>]*>");
        Assert.True(details.Count >= 2);
        // Every card carries a facility id and starts open; one card per facility id.
        Assert.All(details, d => Assert.Matches("data-facility-id=\"\\d+\"", d.Value));
        Assert.All(details, d => Assert.Matches("\\sopen(\\s|>)", d.Value));
        var ids = details.Select(d => Regex.Match(d.Value, "data-facility-id=\"(\\d+)\"").Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains(a.Id.ToString(), ids);
        Assert.Contains(b.Id.ToString(), ids);

        // Summary line: "Facility name · Location – X booked · Y free" (08:00-10:00 in 20-minute slots = 6 free).
        Assert.Equal($"{a.Name} · Test Location – 0 booked · 6 free", SummaryText(html, a.Id));
        Assert.Equal($"{b.Name} · Test Location – 0 booked · 6 free", SummaryText(html, b.Id));
    }

    [Fact]
    public async Task Page_HasExpandAllAndCollapseAllButtons_OutsideTheRefreshedBoard()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var page = await client.GetStringAsync(Page);
        var data = await client.GetStringAsync(Data);

        Assert.Contains("<button type=\"button\" id=\"expand-all\" class=\"btn btn-secondary btn-sm\">Expand all</button>", page);
        Assert.Contains("<button type=\"button\" id=\"collapse-all\" class=\"btn btn-secondary btn-sm\">Collapse all</button>", page);
        // Not part of the refreshed HTML, so a refresh never replaces them.
        Assert.DoesNotContain("expand-all", data);
        Assert.DoesNotContain("collapse-all", data);
    }

    private static string SummaryText(string html, int facilityId)
    {
        var m = Regex.Match(html,
            $"<details[^>]*data-facility-id=\"{facilityId}\"[^>]*>\\s*<summary[^>]*>(.*?)</summary>",
            RegexOptions.Singleline);
        Assert.True(m.Success, $"No card for facility {facilityId}.");
        var text = Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(text), "\\s+", " ").Trim();
    }

    // Two active facilities, each with one practitioner working 08:00-10:00 on a date three weeks ahead.
    private (DateOnly Date, (int Id, string Name) A, (int Id, string Name) B) SeedTwoFacilities()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(21);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        (int, string) Add()
        {
            var name = "Synthetic Clinic " + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var facility = new Facility { Name = name, Location = "Test Location", IsActive = true };
            db.Facilities.Add(facility);
            db.SaveChanges();
            var practitioner = new Practitioner { FullName = "Synthetic Practitioner " + name[^8..], FacilityId = facility.Id, IsActive = true };
            db.Practitioners.Add(practitioner);
            db.SaveChanges();
            db.WorkingHours.Add(new WorkingHours
            {
                PractitionerId = practitioner.Id,
                DayOfWeek = date.DayOfWeek,
                StartTime = TimeSpan.FromHours(8),
                EndTime = TimeSpan.FromHours(10),
                SlotLengthMinutes = 20
            });
            db.SaveChanges();
            return (facility.Id, name);
        }

        return (date, Add(), Add());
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
