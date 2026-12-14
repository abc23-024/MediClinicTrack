using System.Data.Common;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MediClinicTrack.Tests;

// Tasks B2/B3 against REAL MySQL. Skipped unless MCT_TEST_MYSQL is set (CI sets it).
// Uses its own throwaway database. All data is synthetic.
public class ClinicianDayMySqlTests : IAsyncLifetime
{
    private const string ClinicianId = "test-clinician-1";
    private const string PatientUserId = "test-patient-1";
    private static readonly DateTime Start = new(2026, 12, 7, 9, 0, 0);
    // A week after the appointment, so it has started.
    private static readonly DateTimeOffset Later = new(2026, 12, 14, 6, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly IDataProtectionProvider _keys = new EphemeralDataProtectionProvider();

    public ClinicianDayMySqlTests()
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

    // Runs once, just before this context sends its UPDATE: a SEPARATE context records the
    // outcome first. This is "the same clinician clicked in another tab a moment earlier",
    // made deterministic so the test never depends on timing.
    private sealed class OtherTabRecordsFirst(Func<Task> otherClick) : DbCommandInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_done && command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                _done = true;
                await otherClick();
            }
            return result;
        }
    }

    private ApplicationDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .AddInterceptors(interceptors)
            .Options, _keys);

    private static ClinicianDayService NewService(ApplicationDbContext db) =>
        new(db, new ClinicTime(new FixedTime(Later)), new AuditService(db));

    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();
        db.Users.Add(new ApplicationUser { Id = ClinicianId, UserName = "test.clinician.1", IsActive = true });
        db.Users.Add(new ApplicationUser { Id = PatientUserId, UserName = "test.patient.1", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = true, ApplicationUserId = ClinicianId });
        db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = PatientUserId });
        db.AppointmentRequests.Add(new AppointmentRequest
        {
            Id = 1,
            TrackingReference = "MCT-TEST-MYSQL01",
            Status = AppointmentRequestStatuses.Confirmed,
            FacilityId = 1,
            TargetDate = DateOnly.FromDateTime(Start),
            Reason = "Synthetic sore throat",
            PatientId = 1
        });
        db.Appointments.Add(new Appointment
        {
            Id = 1,
            PatientId = 1,
            PractitionerId = 1,
            StartTime = Start,
            EndTime = Start.AddMinutes(20),
            AppointmentRequestId = 1
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    [MySqlFact]
    public async Task MyDay_ReadsTheEncryptedReason_ThroughTheRequestLink()
    {
        await using var db = NewContext();

        var day = await NewService(db).GetDayAsync(ClinicianId, DateOnly.FromDateTime(Start));

        var row = Assert.Single(day.Appointments);
        Assert.Equal("Synthetic sore throat", row.Reason);
        Assert.True(row.CanRecordOutcome);
    }

    [MySqlFact]
    public async Task TwoClicksAtOnce_GiveExactlyOneRecordedOutcome_AndOneAuditRow()
    {
        OutcomeResult? otherResult = null;
        await using var mine = NewContext(new OtherTabRecordsFirst(async () =>
        {
            await using var other = NewContext();
            otherResult = await NewService(other).RecordOutcomeAsync(1, AppointmentStatuses.Completed, ClinicianId);
        }));

        var myResult = await NewService(mine).RecordOutcomeAsync(1, AppointmentStatuses.Missed, ClinicianId);

        Assert.Equal(OutcomeResultKind.Recorded, otherResult!.Kind);
        Assert.Equal(OutcomeResultKind.Refused, myResult.Kind);
        Assert.Equal(ClinicianDayService.AlreadyRecordedMessage, myResult.Message);

        await using var check = NewContext();
        Assert.Equal(AppointmentStatuses.Completed, (await check.Appointments.SingleAsync()).Status);
        var audit = Assert.Single(await check.AuditEntries.ToListAsync());
        Assert.Equal(AuditAction.AppointmentOutcomeRecorded, audit.Action);
        Assert.Equal(PatientUserId, audit.TargetUserId);
        Assert.Equal("Appointment 1: Attended", audit.Summary);
    }
}
