using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Task C3 against REAL MySQL: two receptionists book the same follow-up at once.
// However the timing falls, the patient ends up with exactly ONE new appointment for it (the
// loser's transaction is rolled back, so its appointment never exists), the follow-up points at
// that one, and exactly one FollowUpBooked audit row is written. Also: if the audit insert
// fails, nothing from the attempt is kept.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All names are synthetic.
public class FollowUpBookingMySqlTests : IAsyncLifetime
{
    // Monday 7 Dec 2026 in clinic time. The clock says a week earlier, so it is in the future.
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    private const int FollowUpId = 1;
    private const int OriginalAppointmentId = 1;

    private readonly string _connectionString;

    public FollowUpBookingMySqlTests()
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

    private static FollowUpBookingService NewService(ApplicationDbContext db)
    {
        var clock = new ClinicTime(new FixedTime(LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        var booking = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
        return new FollowUpBookingService(db, slots, booking, new AuditService(db), clock);
    }

    private static string Slot(int hour, int minute) =>
        Monday.ToDateTime(new TimeOnly(hour, minute)).ToString("yyyy-MM-ddTHH:mm");

    // One facility, one practitioner (Mon 08:00-16:00, 20-minute slots), one patient with an
    // attended appointment, an open follow-up on it, and two receptionist accounts.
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
        db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "test-patient-1" });
        db.Appointments.Add(new Appointment
        {
            Id = OriginalAppointmentId, PatientId = 1, PractitionerId = 1,
            StartTime = new DateTime(2026, 11, 30, 9, 0, 0), EndTime = new DateTime(2026, 11, 30, 9, 20, 0),
            Status = AppointmentStatuses.Completed
        });
        db.FollowUps.Add(new FollowUp
        {
            Id = FollowUpId, AppointmentId = OriginalAppointmentId, DueBy = Monday,
            Note = "Synthetic note for reception", CreatedByUserId = "test-clinician-1"
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    // Receptionist B books (09:20) the moment before receptionist A's appointment (09:00) is
    // saved. A is stopped either by its re-check or (under REPEATABLE READ, where the re-check may
    // still see Open) by the Status concurrency token; either way A's transaction rolls back.
    [MySqlFact]
    public async Task OtherBooksWhileWeBook_GivesExactlyOneAppointment()
    {
        FollowUpBookOutcome? other = null;
        await using var dbA = NewContext(new BeforeFirstSaveOf<Appointment>(async () =>
        {
            await using var dbB = NewContext();
            other = await NewService(dbB).BookAsync(FollowUpId, 1, Slot(9, 20), "test-reception-b");
        }));

        var ours = await NewService(dbA).BookAsync(FollowUpId, 1, Slot(9, 0), "test-reception-a");

        Assert.Equal(FollowUpBookOutcomeKind.Booked, other!.Kind);
        Assert.Equal(FollowUpBookOutcomeKind.BookedByOther, ours.Kind);
        await AssertExactlyOneBookingAsync();
    }

    // B books in the gap after A's re-check. The Status concurrency token makes A's UPDATE match
    // no row; A's transaction rolls back, so A's appointment never exists.
    [MySqlFact]
    public async Task OtherBooksAfterOurRecheck_IsCaughtByConcurrencyToken()
    {
        FollowUpBookOutcome? other = null;
        await using var dbA = NewContext(new BeforeFirstSaveOf<FollowUp>(async () =>
        {
            await using var dbB = NewContext();
            other = await NewService(dbB).BookAsync(FollowUpId, 1, Slot(9, 20), "test-reception-b");
        }));

        var ours = await NewService(dbA).BookAsync(FollowUpId, 1, Slot(9, 0), "test-reception-a");

        Assert.Equal(FollowUpBookOutcomeKind.Booked, other!.Kind);
        Assert.Equal(FollowUpBookOutcomeKind.BookedByOther, ours.Kind);
        await AssertExactlyOneBookingAsync();
    }

    // Both click at the same moment for real (no forced timing): still exactly one.
    [MySqlFact]
    public async Task TwoReceptionistsAtOnce_GiveExactlyOneAppointment()
    {
        await using var dbA = NewContext();
        await using var dbB = NewContext();

        var results = await Task.WhenAll(
            NewService(dbA).BookAsync(FollowUpId, 1, Slot(9, 0), "test-reception-a"),
            NewService(dbB).BookAsync(FollowUpId, 1, Slot(9, 20), "test-reception-b"));

        Assert.Single(results, r => r.Kind == FollowUpBookOutcomeKind.Booked);
        await AssertExactlyOneBookingAsync();
    }

    // The audit insert fails after the appointment and the follow-up were saved inside the
    // transaction: everything is rolled back and the error is not swallowed.
    [MySqlFact]
    public async Task AuditWriteFails_RollsBackTheWholeAttempt()
    {
        await using var db = NewContext(new FailOnAuditSave());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewService(db).BookAsync(FollowUpId, 1, Slot(9, 0), "test-reception-a"));

        await using var check = NewContext();
        Assert.Empty(await check.Appointments.AsNoTracking()
            .Where(a => a.Id != OriginalAppointmentId).ToListAsync());
        var followUp = await check.FollowUps.AsNoTracking().SingleAsync();
        Assert.Equal(FollowUpStatuses.Open, followUp.Status);
        Assert.Null(followUp.BookedAppointmentId);
        Assert.Empty(await check.AuditEntries.Where(a => a.Action == AuditAction.FollowUpBooked).ToListAsync());
    }

    private async Task AssertExactlyOneBookingAsync()
    {
        await using var db = NewContext();
        // Not just "one active": the loser's appointment must not exist at all (rolled back,
        // not cancelled).
        var created = await db.Appointments.AsNoTracking()
            .Where(a => a.Id != OriginalAppointmentId)
            .ToListAsync();
        var followUp = await db.FollowUps.AsNoTracking().SingleAsync();

        var booked = Assert.Single(created);
        Assert.NotEqual(AppointmentStatuses.Cancelled, booked.Status);
        Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
        Assert.Equal(booked.Id, followUp.BookedAppointmentId);
        Assert.Single(await db.AuditEntries.Where(a => a.Action == AuditAction.FollowUpBooked).ToListAsync());
    }
}
