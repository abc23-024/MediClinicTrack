using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Task E1/D-12/D-19 against REAL MySQL: if the confirmation audit write fails,
// the appointment insert and the request status change must roll back together.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All names are synthetic.
public class ConfirmMySqlTests : IAsyncLifetime
{
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private const int RequestId = 1;
    private const int PractitionerId = 1;
    private const int PatientId = 1;

    private readonly string _connectionString;

    public ConfirmMySqlTests()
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

    private sealed class FailOnAuditSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditEntry>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("Simulated audit failure");
            return ValueTask.FromResult(result);
        }
    }

    private ApplicationDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .AddInterceptors(interceptors)
            .Options);

    private static ConfirmationService NewService(ApplicationDbContext db)
    {
        var clock = new ClinicTime(new FixedTime(LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        var booking = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
        return new ConfirmationService(db, slots, booking, new AuditService(db));
    }

    private static string Slot(int hour, int minute) =>
        Monday.ToDateTime(new TimeOnly(hour, minute)).ToString("yyyy-MM-ddTHH:mm");

    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();

        db.Users.AddRange(
            new ApplicationUser { Id = "test-patient-user", UserName = "test.patient.confirm", IsActive = true },
            new ApplicationUser { Id = "test-receptionist", UserName = "test.reception.confirm", IsActive = true });

        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner
        {
            Id = PractitionerId,
            FullName = "Test Practitioner",
            FacilityId = 1,
            IsActive = true
        });
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = PractitionerId,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(16),
            SlotLengthMinutes = 20
        });
        db.Patients.Add(new Patient
        {
            Id = PatientId,
            FullName = "Test Patient",
            IdType = "Omang",
            IdNumber = "TEST0001",
            DateOfBirth = new DateOnly(1990, 1, 15),
            ApplicationUserId = "test-patient-user"
        });
        db.AppointmentRequests.Add(new AppointmentRequest
        {
            Id = RequestId,
            TrackingReference = "MCT-TEST-CONFIRM-1",
            Status = AppointmentRequestStatuses.Pending,
            FacilityId = 1,
            TargetDate = Monday,
            Reason = "Synthetic reason for visit",
            PatientId = PatientId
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
    public async Task AuditWriteFails_RollsBackAppointmentStatusAndAudit()
    {
        await using var db = NewContext(new FailOnAuditSave());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewService(db).ConfirmAsync(RequestId, PractitionerId, Slot(9, 0), "test-receptionist"));

        await using var check = NewContext();

        var request = await check.AppointmentRequests.AsNoTracking().SingleAsync();
        Assert.Equal(AppointmentRequestStatuses.Pending, request.Status);

        Assert.Empty(await check.Appointments.AsNoTracking().ToListAsync());

        Assert.Empty(await check.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditAction.AppointmentConfirmed)
            .ToListAsync());
    }
}