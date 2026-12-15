using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class ManagerReportTests
{
    private static readonly DateOnly StartDate = new(2026, 12, 12);
    private static readonly DateOnly EndDate = new(2026, 12, 14);
    private static readonly DateTime Now = new(2026, 12, 13, 22, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ReportCountsOnlyMatchingFacilityDatesAndStatuses()
    {
        await using var db = CreateContext();
        await AssertReportCountsAsync(db);
    }

    [MySqlFact]
    public async Task ReportAggregatesTranslateOnMySql()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDefaultIdentity<ApplicationUser>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddDbContext<ApplicationDbContext>(options => options.UseMySql(connection, ServerVersion.AutoDetect(connection)));
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        try
        {
            await db.Database.MigrateAsync();
            await AssertReportCountsAsync(db);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task AssertReportCountsAsync(ApplicationDbContext db)
    {
        db.Users.Add(new ApplicationUser { Id = "test-report-patient", UserName = "test.report.patient" });
        db.Patients.Add(new Patient { Id = 1, FullName = "Synthetic Patient", IdType = "Omang",
            IdNumber = "TEST0001", ApplicationUserId = "test-report-patient" });
        db.Facilities.AddRange(new Facility { Id = 1 }, new Facility { Id = 2 });
        db.Practitioners.AddRange(new Practitioner { Id = 1, FacilityId = 1 },
            new Practitioner { Id = 2, FacilityId = 2 });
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
            Request(1, StartDate, Now.AddHours(-27)),
            Request(1, EndDate, Now.AddHours(-4)),
            Request(1, StartDate.AddDays(-1), Now.AddDays(-4)),
            Request(2, StartDate, Now.AddDays(-5)),
            Request(1, StartDate, Now.AddDays(-6), AppointmentRequestStatuses.Confirmed));
        db.FollowUps.AddRange(
            FollowUp(1, StartDate),
            FollowUp(2, EndDate),
            FollowUp(3, StartDate, FollowUpStatuses.Booked),
            FollowUp(4, StartDate, FollowUpStatuses.Closed),
            FollowUp(5, StartDate.AddDays(-1)),
            FollowUp(7, StartDate));
        await db.SaveChangesAsync();

        var report = await Service(db).GetAsync(1, StartDate, EndDate);

        Assert.Equal(new ManagerReport(4, 1, 1, 1, 2, TimeSpan.FromHours(27), 2, 1), report);
        Assert.Equal(0.5m, report.NoShowRate);
    }

    [Fact]
    public async Task EmptyReportHasNoOldestWaitOrNoShowRate()
    {
        await using var db = CreateContext();
        var report = await Service(db).GetAsync(1, StartDate, StartDate);

        Assert.Equal(new ManagerReport(0, 0, 0, 0, 0, null, 0, 0), report);
        Assert.Null(report.NoShowRate);
    }

    [Fact]
    public async Task ReversedDateRangeIsRejected()
    {
        await using var db = CreateContext();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Service(db).GetAsync(1, EndDate, StartDate));
    }

    private static ApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ManagerReportService Service(ApplicationDbContext db) =>
        new(db, new ClinicTime(new FixedTimeProvider()));

    private static Appointment Appointment(int id, int practitionerId, DateTime start, string status) =>
        new() { Id = id, PatientId = 1, PractitionerId = practitionerId, StartTime = start,
            EndTime = start.AddMinutes(20), Status = status };

    private static AppointmentRequest Request(int facilityId, DateOnly date, DateTime createdAt,
        string status = AppointmentRequestStatuses.Pending) =>
        new() { PatientId = 1, FacilityId = facilityId, TargetDate = date, CreatedAt = createdAt,
            TrackingReference = $"MCT-TEST-{Guid.NewGuid():N}", Reason = "Synthetic report request", Status = status };

    private static FollowUp FollowUp(int appointmentId, DateOnly dueBy, string status = FollowUpStatuses.Open) =>
        new() { AppointmentId = appointmentId, DueBy = dueBy, Status = status,
            CreatedByUserId = "test-report-patient" };

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
}
