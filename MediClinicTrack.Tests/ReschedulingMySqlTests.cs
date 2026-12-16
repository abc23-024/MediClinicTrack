using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Tasks A4/A5 against REAL MySQL: two receptionists reschedule the same appointment at once.
// However the timing falls, exactly ONE new appointment exists afterwards (the loser's
// transaction is rolled back, so its appointment never exists), the original is cancelled once,
// and one AppointmentRescheduled audit row is written. Also: if the audit insert fails, nothing
// changes; and the request link moves without breaking its unique index.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All names are synthetic.
public class ReschedulingMySqlTests : IAsyncLifetime
{
    // Monday 7 Dec 2026 in clinic time. The clock says a week earlier, so it is in the future.
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    private const int OriginalId = 1;
    private const int AttendedId = 2;
    private const int RequestId = 1;
    private const int FollowUpId = 1;

    private readonly string _connectionString;

    public ReschedulingMySqlTests()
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

    // A clock a test can move forward (e.g. from inside the race hook).
    private sealed class MovableTime(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    // Runs once, just before the first save that adds or changes an entity of type T:
    // "the other receptionist clicked a moment earlier", made deterministic.
    private sealed class BeforeFirstSaveOf<T>(Func<Task> action) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done && eventData.Context!.ChangeTracker.Entries()
                    .Any(e => e.State is EntityState.Added or EntityState.Modified && e.Entity is T))
            {
                _done = true;
                await action();
            }
            return result;
        }
    }

    // Simulates the audit write failing (e.g. the database refusing the insert).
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

    private static ReschedulingService NewService(ApplicationDbContext db, TimeProvider? time = null)
    {
        var clock = new ClinicTime(time ?? new FixedTime(LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        var booking = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
        return new ReschedulingService(db, slots, booking, new AuditService(db), clock);
    }

    private static DateTime At(int hour, int minute) => Monday.ToDateTime(new TimeOnly(hour, minute));
    private static string Slot(int hour, int minute) => At(hour, minute).ToString("yyyy-MM-ddTHH:mm");

    // One facility, one practitioner (Mon 08:00-16:00, 20-minute slots), one patient whose
    // Monday 08:00 appointment was confirmed from a request AND answers a booked follow-up
    // (so both links are exercised), and two receptionist accounts.
    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();

        db.Users.AddRange(
            new ApplicationUser { Id = "test-patient-1", UserName = "test.patient.1", IsActive = true },
            new ApplicationUser { Id = "test-clinician-1", UserName = "test.clinician.1", IsActive = true },
            new ApplicationUser { Id = "test-reception-a", UserName = "test.reception.a", IsActive = true },
            new ApplicationUser { Id = "test-reception-b", UserName = "test.reception.b", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = true, ApplicationUserId = "test-clinician-1" });
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = 1,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(16),
            SlotLengthMinutes = 20
        });
        db.Patients.Add(new Patient
        {
            Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001",
            DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "test-patient-1"
        });
        db.AppointmentRequests.Add(new AppointmentRequest
        {
            Id = RequestId,
            TrackingReference = "MCT-TEST-RESCHEDULE-1",
            Status = AppointmentRequestStatuses.Confirmed,
            FacilityId = 1,
            TargetDate = Monday,
            Reason = "Synthetic reason for visit",
            PatientId = 1
        });
        await db.SaveChangesAsync();

        db.Appointments.AddRange(
            new Appointment
            {
                Id = OriginalId, PatientId = 1, PractitionerId = 1,
                StartTime = At(8, 0), EndTime = At(8, 20),
                Status = AppointmentStatuses.Scheduled, AppointmentRequestId = RequestId
            },
            new Appointment
            {
                Id = AttendedId, PatientId = 1, PractitionerId = 1,
                StartTime = new DateTime(2026, 11, 30, 9, 0, 0), EndTime = new DateTime(2026, 11, 30, 9, 20, 0),
                Status = AppointmentStatuses.Completed
            });
        await db.SaveChangesAsync();

        db.FollowUps.Add(new FollowUp
        {
            Id = FollowUpId, AppointmentId = AttendedId, DueBy = Monday, Status = FollowUpStatuses.Booked,
            BookedAppointmentId = OriginalId, CreatedByUserId = "test-clinician-1"
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    // Receptionist B moves the appointment (to 09:20) the moment before receptionist A's new
    // appointment (09:00) is saved. A's conditional release then matches no row, so A's whole
    // transaction (including A's new appointment) rolls back.
    [MySqlFact]
    public async Task OtherMovesItWhileWeBook_GivesExactlyOneNewAppointment()
    {
        RescheduleOutcome? other = null;
        await using var dbA = NewContext(new BeforeFirstSaveOf<Appointment>(async () =>
        {
            await using var dbB = NewContext();
            other = await NewService(dbB).RescheduleAsync(OriginalId, 1, Slot(9, 20), "test-reception-b");
        }));

        var ours = await NewService(dbA).RescheduleAsync(OriginalId, 1, Slot(9, 0), "test-reception-a");

        Assert.Equal(RescheduleOutcomeKind.Rescheduled, other!.Kind);
        Assert.Equal(RescheduleOutcomeKind.ChangedByOther, ours.Kind);
        Assert.Equal(ReschedulingService.ChangedByOtherMessage, ours.Message);
        var moved = await AssertMovedExactlyOnceAsync();
        Assert.Equal(At(9, 20), moved.StartTime);
    }

    // Both click at the same moment for real (no forced timing): still exactly one.
    [MySqlFact]
    public async Task TwoReceptionistsAtOnce_GiveExactlyOneNewAppointment()
    {
        await using var dbA = NewContext();
        await using var dbB = NewContext();

        var results = await Task.WhenAll(
            NewService(dbA).RescheduleAsync(OriginalId, 1, Slot(9, 0), "test-reception-a"),
            NewService(dbB).RescheduleAsync(OriginalId, 1, Slot(9, 20), "test-reception-b"));

        Assert.Single(results, r => r.Kind == RescheduleOutcomeKind.Rescheduled);
        await AssertMovedExactlyOnceAsync();
    }

    // The request link is cleared on the original before it is set on the new appointment, so the
    // unique index on AppointmentRequestId is never broken; the follow-up link moves too.
    [MySqlFact]
    public async Task Reschedule_MovesTheRequestAndFollowUpLinks()
    {
        await using var db = NewContext();

        var outcome = await NewService(db).RescheduleAsync(OriginalId, 1, Slot(10, 0), "test-reception-a");

        Assert.Equal(RescheduleOutcomeKind.Rescheduled, outcome.Kind);
        var moved = await AssertMovedExactlyOnceAsync();
        Assert.Equal(outcome.NewAppointmentId, moved.Id);
        Assert.Equal(At(10, 0), moved.StartTime);

        await using var check = NewContext();
        var audit = await check.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.Action == AuditAction.AppointmentRescheduled);
        Assert.Equal("test-patient-1", audit.TargetUserId);
        Assert.Equal($"Appointment {OriginalId} on 2026-12-07 08:00 moved to appointment {moved.Id} on 2026-12-07 10:00",
            audit.Summary);
    }

    // The audit insert fails after the new appointment, the release and the links were written
    // inside the transaction: everything is rolled back and the error is not swallowed.
    [MySqlFact]
    public async Task AuditWriteFails_ChangesNothing()
    {
        await using var db = NewContext(new FailOnAuditSave());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewService(db).RescheduleAsync(OriginalId, 1, Slot(9, 0), "test-reception-a"));

        await using var check = NewContext();
        var appointments = await check.Appointments.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(new[] { OriginalId, AttendedId }, appointments.Select(a => a.Id));   // no new appointment
        var original = appointments.Single(a => a.Id == OriginalId);
        Assert.Equal(AppointmentStatuses.Scheduled, original.Status);
        Assert.Equal(RequestId, original.AppointmentRequestId);
        Assert.Equal(OriginalId, (await check.FollowUps.AsNoTracking().SingleAsync()).BookedAppointmentId);
        Assert.Empty(await check.AuditEntries.Where(a => a.Action == AuditAction.AppointmentRescheduled).ToListAsync());
    }

    // The checks pass at 07:59 clinic time; the clock reaches 08:00 (the original's start) while
    // our new appointment is being saved, i.e. between the check and the conditional release.
    // The release requires StartTime > now, matches no row, and the whole transaction rolls back:
    // no new appointment exists, the original and both links are unchanged, no audit row.
    [MySqlFact]
    public async Task ClockPassesStartBeforeRelease_RollsBack_NoNewAppointment()
    {
        // Clinic time is UTC+2: clinic 07:59 on Monday is 05:59 UTC.
        var clock = new MovableTime(new DateTimeOffset(At(5, 59), TimeSpan.Zero));
        await using var db = NewContext(new BeforeFirstSaveOf<Appointment>(() =>
        {
            clock.UtcNow = new DateTimeOffset(At(6, 0), TimeSpan.Zero);   // clinic 08:00
            return Task.CompletedTask;
        }));

        var outcome = await NewService(db, clock).RescheduleAsync(OriginalId, 1, Slot(9, 0), "test-reception-a");

        Assert.Equal(RescheduleOutcomeKind.Refused, outcome.Kind);
        Assert.Contains("already started", outcome.Message);

        await using var check = NewContext();
        var appointments = await check.Appointments.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(new[] { OriginalId, AttendedId }, appointments.Select(a => a.Id));   // rolled back, not cancelled
        var original = appointments.Single(a => a.Id == OriginalId);
        Assert.Equal(AppointmentStatuses.Scheduled, original.Status);
        Assert.Equal(RequestId, original.AppointmentRequestId);
        Assert.Equal(OriginalId, (await check.FollowUps.AsNoTracking().SingleAsync()).BookedAppointmentId);
        Assert.Empty(await check.AuditEntries.Where(a => a.Action == AuditAction.AppointmentRescheduled).ToListAsync());
    }

    // Returns the one new appointment after checking: it exists alone (the loser's does not exist
    // at all - rolled back, not cancelled), the original is Cancelled with no request link, both
    // links point at the new one, and exactly one audit row was written.
    private async Task<Appointment> AssertMovedExactlyOnceAsync()
    {
        await using var db = NewContext();
        var created = await db.Appointments.AsNoTracking()
            .Where(a => a.Id != OriginalId && a.Id != AttendedId)
            .ToListAsync();
        var moved = Assert.Single(created);
        Assert.Equal(AppointmentStatuses.Scheduled, moved.Status);
        Assert.Equal(RequestId, moved.AppointmentRequestId);

        var original = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == OriginalId);
        Assert.Equal(AppointmentStatuses.Cancelled, original.Status);
        Assert.Null(original.AppointmentRequestId);

        Assert.Equal(moved.Id, (await db.FollowUps.AsNoTracking().SingleAsync()).BookedAppointmentId);
        Assert.Single(await db.AuditEntries.Where(a => a.Action == AuditAction.AppointmentRescheduled).ToListAsync());
        return moved;
    }
}
