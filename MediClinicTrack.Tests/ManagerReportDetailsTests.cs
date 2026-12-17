using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore.Diagnostics;
namespace MediClinicTrack.Tests;

public class ManagerReportDetailsTests
{
    private static readonly DateOnly StartDate = new(2026, 12, 12);
    private static readonly DateOnly EndDate = new(2026, 12, 14);
    // 22:30 UTC on the 13th is 00:30 on the 14th in Botswana, so "today" is 14 Dec 2026.
    private static readonly DateTime Now = new(2026, 12, 13, 22, 30, 0, DateTimeKind.Utc);

    private static readonly string[] AllTypes =
    {
        ManagerReportTypes.Appointments, ManagerReportTypes.Attended, ManagerReportTypes.DidNotAttend,
        ManagerReportTypes.Cancelled, ManagerReportTypes.NoShowRate, ManagerReportTypes.PendingRequests,
        ManagerReportTypes.OldestWait, ManagerReportTypes.OpenFollowUps, ManagerReportTypes.OverdueFollowUps
    };

    [Fact]
    public async Task EveryTileMatchesItsList()
    {
        await using var db = CreateContext();
        await SeedReportDataAsync(db);
        await AssertEveryTileMatchesItsListAsync(db);
    }

    private static async Task AssertEveryTileMatchesItsListAsync(ApplicationDbContext db)
    {
        var report = await new ManagerReportService(db, Clock()).GetAsync(1, StartDate, EndDate);
        var details = Details(db);

        async Task AssertTotalAsync(string reportType, int expected)
        {
            var model = await details.GetAsync(reportType, 1, StartDate, EndDate, 1);
            Assert.NotNull(model);
            Assert.Equal(expected, model!.Total);
            Assert.Equal(expected, model.Rows.Count);
        }

        await AssertTotalAsync(ManagerReportTypes.Appointments, report.Appointments);
        await AssertTotalAsync(ManagerReportTypes.Attended, report.Attended);
        await AssertTotalAsync(ManagerReportTypes.DidNotAttend, report.DidNotAttend);
        await AssertTotalAsync(ManagerReportTypes.Cancelled, report.Cancelled);
        await AssertTotalAsync(ManagerReportTypes.NoShowRate, report.Attended + report.DidNotAttend);
        await AssertTotalAsync(ManagerReportTypes.PendingRequests, report.PendingRequests);
        await AssertTotalAsync(ManagerReportTypes.OldestWait, report.PendingRequests);
        await AssertTotalAsync(ManagerReportTypes.OpenFollowUps, report.OpenFollowUps);
        await AssertTotalAsync(ManagerReportTypes.OverdueFollowUps, report.OverdueFollowUps);
    }

    [MySqlFact]
    public async Task ListsMatchTilesAndHidePrivateTextOnMySql()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var commands = new List<string>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDefaultIdentity<ApplicationUser>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddDbContext<ApplicationDbContext>(options => options
            .UseMySql(connection, ServerVersion.AutoDetect(connection))
            .LogTo(commands.Add, new[] { RelationalEventId.CommandExecuting }));
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        try
        {
            await db.Database.MigrateAsync();
            await SeedReportDataAsync(db);
            commands.Clear();   // from here on, only the report queries are recorded

            await AssertEveryTileMatchesItsListAsync(db);

            foreach (var reportType in AllTypes)
            {
                var model = await Details(db).GetAsync(reportType, 1, StartDate, EndDate, 1);
                Assert.NotNull(model);
                foreach (var cell in model!.Rows.SelectMany(row => row))
                    Assert.DoesNotContain("PRIVATE", cell);
            }

            // While names are hidden, no report query may read the Patients table at all.
            if (!ManagerReportDetailsService.ShowPatientNames)
                Assert.DoesNotContain(commands, sql => sql.Contains("`Patients`"));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task ListsNeverShowReasonsOrNotes()
    {
        await using var db = CreateContext();
        await SeedReportDataAsync(db);

        foreach (var reportType in AllTypes)
        {
            var model = await Details(db).GetAsync(reportType, 1, StartDate, EndDate, 1);
            Assert.NotNull(model);
            foreach (var cell in model!.Rows.SelectMany(row => row))
                Assert.DoesNotContain("PRIVATE", cell);
        }
    }

    [Fact]
    public async Task PendingRequestsAreOldestFirst()
    {
        await using var db = CreateContext();
        await SeedReportDataAsync(db);

        var model = await Details(db).GetAsync(ManagerReportTypes.PendingRequests, 1, StartDate, EndDate, 1);

        Assert.Equal(new[] { "A", "B" }, model!.Rows.Select(row => row[0]).ToArray());
    }

    [Fact]
    public async Task OverdueListHoldsOnlyTheOverdueFollowUp()
    {
        await using var db = CreateContext();
        await SeedReportDataAsync(db);
        var details = Details(db);

        var overdue = await details.GetAsync(ManagerReportTypes.OverdueFollowUps, 1, StartDate, EndDate, 1);
        Assert.Equal(1, overdue!.Total);
        Assert.Contains(overdue.Rows.Single(), cell => cell == "Overdue by 2 days");

        // The follow-up due today is open but not overdue yet.
        var open = await details.GetAsync(ManagerReportTypes.OpenFollowUps, 1, StartDate, EndDate, 1);
        Assert.Contains(open!.Rows, row => row.Contains("Due today"));
    }

    [Fact]
    public async Task UnknownReportTypeOrFacilityGivesNothing()
    {
        await using var db = CreateContext();
        await SeedReportDataAsync(db);
        var details = Details(db);

        Assert.Null(await details.GetAsync("not-a-report", 1, StartDate, EndDate, 1));
        Assert.Null(await details.GetAsync(null, 1, StartDate, EndDate, 1));
        Assert.Null(await details.GetAsync(ManagerReportTypes.Attended, 999, StartDate, EndDate, 1));
    }

    [Fact]
    public async Task PageNumberIsClampedToTheLastPage()
    {
        await using var db = CreateContext();
        SeedBase(db);
        var start = StartDate.ToDateTime(TimeOnly.MinValue);
        for (var i = 1; i <= 26; i++)
            db.Appointments.Add(Appointment(i, 1, start.AddMinutes(i * 20), AppointmentStatuses.Completed));
        await db.SaveChangesAsync();

        var model = await Details(db).GetAsync(ManagerReportTypes.Attended, 1, StartDate, EndDate, 99);

        Assert.Equal(26, model!.Total);
        Assert.Equal(2, model.PageCount);
        Assert.Equal(2, model.Page);
        Assert.Single(model.Rows);
    }

    [Theory]
    [InlineData("2026-12-01", "2026-12-31", false, false)]
    [InlineData("2025-12-31", "2026-12-31", false, false)]   // 366 days: allowed
    [InlineData("2025-12-30", "2026-12-31", false, true)]    // 367 days: refused
    [InlineData("2026-12-31", "2026-12-01", true, false)]    // reversed: refused
    public void RangeRule_IsOneRuleForBothPages(string from, string to, bool fromRefused, bool toRefused)
    {
        var (fromError, toError) = ManagerReportPageService.CheckRange(
            DateOnly.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOnly.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture));

        Assert.Equal(fromRefused, fromError is not null);
        Assert.Equal(toRefused, toError is not null);
    }

    [Fact]
    public async Task NoShowNote_UsesTheSamePercentageAsTheTile()
    {
        await using var db = CreateContext();
        SeedBase(db);
        var start = StartDate.ToDateTime(TimeOnly.MinValue);
        db.Appointments.AddRange(
            Appointment(1, 1, start.AddHours(1), AppointmentStatuses.Completed),
            Appointment(2, 1, start.AddHours(2), AppointmentStatuses.Completed),
            Appointment(3, 1, start.AddHours(3), AppointmentStatuses.Missed));   // 1 missed of 3 outcomes
        await db.SaveChangesAsync();

        var report = await new ManagerReportService(db, Clock()).GetAsync(1, StartDate, EndDate);
        var tileText = ManagerReportPageService.Percent(report.NoShowRate!.Value);
        var model = await Details(db).GetAsync(ManagerReportTypes.NoShowRate, 1, StartDate, EndDate, 1);

        Assert.Equal("33.3%", tileText);
        Assert.Contains($"({tileText})", model!.SummaryNote);
    }

    [Fact]
    public async Task WhileNamesAreHidden_NoPatientNameReachesAnyList()
    {
        // Only applies while names are hidden. If the setting is ever turned back on, this is a no-op.
        if (ManagerReportDetailsService.ShowPatientNames) return;

        await using var db = CreateContext();
        await SeedReportDataAsync(db);

        foreach (var reportType in AllTypes)
        {
            var model = await Details(db).GetAsync(reportType, 1, StartDate, EndDate, 1);
            Assert.NotNull(model);
            foreach (var cell in model!.Rows.SelectMany(row => row))
                Assert.DoesNotContain("Synthetic Patient", cell);
        }
    }

    private static void SeedBase(ApplicationDbContext db)
    {
        db.Users.Add(new ApplicationUser { Id = "test-details-patient", UserName = "test.details.patient" });
        db.Patients.Add(new Patient { Id = 1, FullName = "Synthetic Patient", IdType = "Omang",
            IdNumber = "TEST0001", ApplicationUserId = "test-details-patient" });
        db.Facilities.AddRange(new Facility { Id = 1, Name = "Test Clinic One" },
            new Facility { Id = 2, Name = "Test Clinic Two" });
        db.Practitioners.AddRange(new Practitioner { Id = 1, FacilityId = 1, FullName = "Dr Test One" },
            new Practitioner { Id = 2, FacilityId = 2, FullName = "Dr Test Two" });
    }

    // The same data as ManagerReportTests, so the expected numbers are already known.
    private static async Task SeedReportDataAsync(ApplicationDbContext db)
    {
        SeedBase(db);
        var start = StartDate.ToDateTime(TimeOnly.MinValue);
        var end = EndDate.ToDateTime(new TimeOnly(23, 59));
        db.Appointments.AddRange(
            Appointment(1, 1, start, AppointmentStatuses.Completed),
            Appointment(2, 1, end, AppointmentStatuses.Missed),
            Appointment(3, 1, start.AddHours(1), AppointmentStatuses.Cancelled),
            Appointment(4, 1, start.AddHours(2), AppointmentStatuses.Scheduled),
            Appointment(5, 1, start.AddSeconds(-1), AppointmentStatuses.Completed),
            Appointment(6, 1, end.AddMinutes(1), AppointmentStatuses.Missed),
            Appointment(7, 2, start, AppointmentStatuses.Missed));
        db.AppointmentRequests.AddRange(
            Request("A", 1, StartDate, Now.AddHours(-27)),
            Request("B", 1, EndDate, Now.AddHours(-4)),
            Request("C", 1, StartDate.AddDays(-1), Now.AddDays(-4)),
            Request("D", 2, StartDate, Now.AddDays(-5)),
            Request("E", 1, StartDate, Now.AddDays(-6), AppointmentRequestStatuses.Confirmed));
        db.FollowUps.AddRange(
            FollowUp(1, StartDate),
            FollowUp(2, EndDate),
            FollowUp(3, StartDate, FollowUpStatuses.Booked),
            FollowUp(4, StartDate, FollowUpStatuses.Closed),
            FollowUp(5, StartDate.AddDays(-1)),
            FollowUp(7, StartDate));
        await db.SaveChangesAsync();
    }

    private static ApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ClinicTime Clock() => new(new FixedTimeProvider());

    private static ManagerReportDetailsService Details(ApplicationDbContext db) => new(db, Clock());

    private static Appointment Appointment(int id, int practitionerId, DateTime start, string status) =>
        new() { Id = id, PatientId = 1, PractitionerId = practitionerId, StartTime = start,
            EndTime = start.AddMinutes(20), Status = status };

    private static AppointmentRequest Request(string reference, int facilityId, DateOnly date, DateTime createdAt,
        string status = AppointmentRequestStatuses.Pending) =>
        new() { PatientId = 1, FacilityId = facilityId, TargetDate = date, CreatedAt = createdAt,
            TrackingReference = reference, Reason = "PRIVATE-REASON-TEXT", Status = status };

    // If your FollowUp's note property has another name, change "Note" or delete that line.
    private static FollowUp FollowUp(int appointmentId, DateOnly dueBy, string status = FollowUpStatuses.Open) =>
        new() { AppointmentId = appointmentId, DueBy = dueBy, Status = status,
            Note = "PRIVATE-NOTE-TEXT", CreatedByUserId = "test-details-patient" };

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
}