using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

// Task B3 against REAL MySQL: aggregates + date-range translation on the real provider.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
public class AppointmentOutcomesMySqlTests : IAsyncLifetime
{
    // Fixed clinic-local "now": UTC 2026-12-17 10:00 → clinic (UTC+2) 2026-12-17 12:00.
    // Therefore "today" = 2026-12-17 and any Scheduled before that is Awaiting outcome.
    private static readonly DateTimeOffset FixedUtc = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;

    public AppointmentOutcomesMySqlTests()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable) ?? "";
        _connectionString = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
    }

    private static bool Enabled =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable));

    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options);

    private static AppointmentOutcomesReportService NewService(ApplicationDbContext db) =>
        new(db, new ClinicTime(new FixedTime(FixedUtc)));

    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();

        db.Users.Add(new ApplicationUser
        {
            Id = "test-b3-patient-user", UserName = "test.b3.patient", IsActive = true
        });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner
        {
            Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = true
        });
        db.Patients.Add(new Patient
        {
            Id = 1, FullName = "Test Patient", IdType = "National ID", IdNumber = "TEST0001",
            DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "test-b3-patient-user"
        });
        db.Appointments.AddRange(
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 15, 9, 0, 0), EndTime = new DateTime(2026, 12, 15, 9, 20, 0), Status = AppointmentStatuses.Completed },
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 16, 9, 0, 0), EndTime = new DateTime(2026, 12, 16, 9, 20, 0), Status = AppointmentStatuses.Missed },
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 14, 9, 0, 0), EndTime = new DateTime(2026, 12, 14, 9, 20, 0), Status = AppointmentStatuses.Cancelled },
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 10, 9, 0, 0), EndTime = new DateTime(2026, 12, 10, 9, 20, 0), Status = AppointmentStatuses.Scheduled },
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 20, 9, 0, 0), EndTime = new DateTime(2026, 12, 20, 9, 20, 0), Status = AppointmentStatuses.Scheduled },
            new Appointment { PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 11, 30, 9, 0, 0), EndTime = new DateTime(2026, 11, 30, 9, 20, 0), Status = AppointmentStatuses.Completed }
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    [MySqlFact]
    public async Task Report_CountsAndNoShowRate_TranslateOnRealMySql()
    {
        await using var db = NewContext();
        var model = await NewService(db).GetAsync(
            facilityId: 1, fromText: "2026-12-01", toText: "2026-12-17", practitionerId: null);

        Assert.NotNull(model.Tiles);
        // In range: 12-10 Scheduled (awaiting), 12-14 Cancelled, 12-15 Completed, 12-16 Missed.
        // Out of range: 12-20 (after) and 11-30 (before).
        Assert.Equal("4", ValueOf(model.Tiles!, "outcomes-total"));
        Assert.Equal("1", ValueOf(model.Tiles!, "outcomes-completed"));
        Assert.Equal("1", ValueOf(model.Tiles!, "outcomes-missed"));
        Assert.Equal("1", ValueOf(model.Tiles!, "outcomes-cancelled"));
        Assert.Equal("1", ValueOf(model.Tiles!, "outcomes-awaiting"));
        Assert.Equal("50%", ValueOf(model.Tiles!, "outcomes-no-show")); // 1 / (1 + 1)
    }

    private static string ValueOf(IReadOnlyList<ReportTile> tiles, string id) =>
        tiles.Single(t => t.Id == id).Value;
}