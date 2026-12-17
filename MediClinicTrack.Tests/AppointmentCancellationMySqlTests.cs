using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

public class AppointmentCancellationMySqlTests : IAsyncLifetime
{
    private readonly string connection = $"{(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable) ?? "").TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
    private readonly IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
    private static readonly DateTime Start = new(2026, 12, 7, 9, 0, 0);
    private static readonly ClinicTime Clock = new(new FixedTime());
    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    }
    private ApplicationDbContext Db(params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<ApplicationDbContext>().UseMySql(connection, ServerVersion.AutoDetect(connection))
            .AddInterceptors(interceptors).Options, protection);
    private static AppointmentCancellationService CancelService(ApplicationDbContext db) => new(db, Clock, NullLogger<AppointmentCancellationService>.Instance);
    private static ConfirmationService ConfirmService(ApplicationDbContext db)
    {
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, Clock);
        return new(db, slots, new BookingService(db, slots, Clock, NullLogger<BookingService>.Instance), new AuditService(db));
    }
    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable))) return;
        await using var db = Db();
        await db.Database.MigrateAsync();
        foreach (var id in new[] { "patient", "reception-a", "reception-b" })
            db.Users.Add(new ApplicationUser { Id = id, UserName = id, IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Synthetic Clinic", Location = "Test", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FacilityId = 1, FullName = "Synthetic Practitioner", IsActive = true });
        db.WorkingHours.Add(new WorkingHours { PractitionerId = 1, DayOfWeek = Start.DayOfWeek,
            StartTime = TimeSpan.FromHours(8), EndTime = TimeSpan.FromHours(10), SlotLengthMinutes = 20 });
        db.Patients.Add(new Patient { Id = 1, ApplicationUserId = "patient", FullName = "Synthetic Patient",
            IdType = "Passport", IdNumber = "TEST01", DateOfBirth = new DateOnly(1990, 1, 1) });
        db.AppointmentRequests.Add(new AppointmentRequest { Id = 1, PatientId = 1, FacilityId = 1,
            TrackingReference = "MCT-RACE-01", TargetDate = DateOnly.FromDateTime(Start), Reason = "Synthetic reason" });
        await db.SaveChangesAsync();
    }
    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable))) return;
        await using var db = Db();
        await db.Database.EnsureDeletedAsync();
    }

    private async Task SeedBookedFollowUpAsync()
    {
        await using var db = Db();

        db.Users.Add(new ApplicationUser
        {
            Id = "clinician",
            UserName = "clinician",
            IsActive = true
        });

        var originalStart = Start.AddDays(-14);

        db.Appointments.AddRange(
            new Appointment
            {
                Id = 10,
                PatientId = 1,
                PractitionerId = 1,
                StartTime = originalStart,
                EndTime = originalStart.AddMinutes(20),
                Status = AppointmentStatuses.Completed
            },
            new Appointment
            {
                Id = 11,
                PatientId = 1,
                PractitionerId = 1,
                StartTime = Start,
                EndTime = Start.AddMinutes(20),
                Status = AppointmentStatuses.Scheduled
            });

        await db.SaveChangesAsync();

        db.FollowUps.Add(new FollowUp
        {
            Id = 1,
            AppointmentId = 10,
            BookedAppointmentId = 11,
            DueBy = DateOnly.FromDateTime(Start),
            Note = "Synthetic follow-up note",
            Status = FollowUpStatuses.Booked,
            CreatedByUserId = "clinician",
            CreatedAt = new DateTime(
                2026, 11, 23, 8, 0, 0, DateTimeKind.Utc)
        });

        await db.SaveChangesAsync();
    }

    [MySqlFact]
    public async Task CancelBookedFollowUp_ReopensFollowUpInMySql()
    {
        await SeedBookedFollowUpAsync();

        await using (var db = Db())
        {
            var result = await CancelService(db).CancelAsync(
                11,
                CancellationReasons.PatientRequested,
                "reception-a");

            Assert.True(result.Success);
        }

        await using var check = Db();

        var cancelled = await check.Appointments
            .SingleAsync(a => a.Id == 11);

        var original = await check.Appointments
            .SingleAsync(a => a.Id == 10);

        var followUp = await check.FollowUps
            .SingleAsync(f => f.Id == 1);

        Assert.Equal(
            AppointmentStatuses.Cancelled,
            cancelled.Status);

        Assert.Null(cancelled.OccupiedStartTime);

        Assert.Equal(
            CancellationReasons.PatientRequested,
            cancelled.CancellationReason);

        Assert.Equal(FollowUpStatuses.Open, followUp.Status);
        Assert.Null(followUp.BookedAppointmentId);

        // Original follow-up information is preserved.
        Assert.Equal(10, followUp.AppointmentId);
        Assert.Equal(DateOnly.FromDateTime(Start), followUp.DueBy);
        Assert.Equal("Synthetic follow-up note", followUp.Note);
        Assert.Equal("clinician", followUp.CreatedByUserId);

        Assert.Equal(
            AppointmentStatuses.Completed,
            original.Status);

        var audit = Assert.Single(
            await check.AuditEntries
                .Where(a =>
                    a.Action == AuditAction.AppointmentCancelled)
                .ToListAsync());

        Assert.Equal("patient", audit.TargetUserId);
        Assert.Equal("reception-a", audit.ActorUserId);
        Assert.Equal("Appointment #11 cancelled.", audit.Summary);
    }

    [MySqlFact]
    public async Task ReopenedFollowUp_CanBeBookedAgainInMySql()
    {
        await SeedBookedFollowUpAsync();

        await using (var cancelDb = Db())
        {
            var cancellation = await CancelService(cancelDb)
                .CancelAsync(
                    11,
                    CancellationReasons.PatientRequested,
                    "reception-a");

            Assert.True(cancellation.Success);
        }

        await using (var bookingDb = Db())
        {
            var slots = new SlotService(
                bookingDb,
                NullLogger<SlotService>.Instance,
                Clock);

            var booking = new BookingService(
                bookingDb,
                slots,
                Clock,
                NullLogger<BookingService>.Instance);

            var service = new FollowUpBookingService(
                bookingDb,
                slots,
                booking,
                new AuditService(bookingDb),
                Clock);

            var result = await service.BookAsync(
                1,
                1,
                Start.ToString("yyyy-MM-ddTHH:mm"),
                "reception-b");

            Assert.Equal(
                FollowUpBookOutcomeKind.Booked,
                result.Kind);
        }

        await using var check = Db();

        var followUp = await check.FollowUps
            .SingleAsync(f => f.Id == 1);

        Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
        Assert.NotNull(followUp.BookedAppointmentId);
        Assert.NotEqual((int?)11, followUp.BookedAppointmentId);

        var replacement = await check.Appointments
            .SingleAsync(a => a.Id == followUp.BookedAppointmentId);

        Assert.Equal(
            AppointmentStatuses.Scheduled,
            replacement.Status);

        Assert.Equal(1, replacement.PatientId);
        Assert.Equal(Start, replacement.StartTime);

        var cancelled = await check.Appointments
            .SingleAsync(a => a.Id == 11);

        Assert.Equal(
            AppointmentStatuses.Cancelled,
            cancelled.Status);

        Assert.Single(await check.AuditEntries
            .Where(a => a.Action == AuditAction.AppointmentCancelled)
            .ToListAsync());

        Assert.Single(await check.AuditEntries
            .Where(a => a.Action == AuditAction.FollowUpBooked)
            .ToListAsync());
    }

[MySqlFact]
public async Task CancellationAuditFailure_RollsBackFollowUpReopening()
{
    await SeedBookedFollowUpAsync();

    await using (var db = Db(new FailCancellationAudit()))
    {
        var exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => CancelService(db).CancelAsync(
                    11,
                    CancellationReasons.PatientRequested,
                    "reception-a"));

        Assert.Equal(
            "Synthetic cancellation audit failure.",
            exception.Message);
    }

    await using var check = Db();

    var appointment = await check.Appointments
        .SingleAsync(a => a.Id == 11);

    var followUp = await check.FollowUps
        .SingleAsync(f => f.Id == 1);

    Assert.Equal(
        AppointmentStatuses.Scheduled,
        appointment.Status);

    Assert.Null(appointment.CancellationReason);
    Assert.Equal(Start, appointment.OccupiedStartTime);

    Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
    Assert.Equal((int?)11, followUp.BookedAppointmentId);

    Assert.Empty(await check.AuditEntries
        .Where(a =>
            a.Action == AuditAction.AppointmentCancelled)
        .ToListAsync());
}

    [MySqlFact]
    public async Task TwoReceptionists_CancelSameAppointment_ExactlyOneSucceeds()
    {
        await using (var seed = Db())
        {
            var request = await seed.AppointmentRequests.SingleAsync();
            request.Status = AppointmentRequestStatuses.Confirmed;
            seed.Appointments.Add(new Appointment { Id = 1, PatientId = 1, PractitionerId = 1, AppointmentRequestId = 1,
                StartTime = Start, EndTime = Start.AddMinutes(20) });
            await seed.SaveChangesAsync();
        }
        // Both contexts reach the guarded SQL update before either may execute it.
        var gate = new UpdateGate();
        await using var a = Db(gate);
        await using var b = Db(gate);
        var results = await Task.WhenAll(
            CancelService(a).CancelAsync(1, CancellationReasons.PatientRequested, "reception-a"),
            CancelService(b).CancelAsync(1, CancellationReasons.PractitionerUnavailable, "reception-b"));
        Assert.Single(results, r => r.Success);
        Assert.Single(results, r => !r.Success);
        await using var check = Db();
        var saved = await check.Appointments.SingleAsync();
        Assert.Equal(AppointmentStatuses.Cancelled, saved.Status);
        Assert.Null(saved.OccupiedStartTime);
        Assert.Equal(AppointmentRequestStatuses.Cancelled, (await check.AppointmentRequests.SingleAsync()).Status);
        var audit = Assert.Single(await check.AuditEntries.Where(x => x.Action == AuditAction.AppointmentCancelled).ToListAsync());
        Assert.Equal("patient", audit.TargetUserId);
        Assert.Equal(results[0].Success ? "reception-a" : "reception-b", audit.ActorUserId);
        Assert.Equal(results[0].Success ? CancellationReasons.PatientRequested : CancellationReasons.PractitionerUnavailable, saved.CancellationReason);
        Assert.Equal("Appointment #1 cancelled.", audit.Summary);
    }

    private sealed class UpdateGate : DbCommandInterceptor
    {
        private int arrived;
        private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("`Appointments`"))
            {
                if (Interlocked.Increment(ref arrived) == 2) ready.TrySetResult(true);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }
    }

    [MySqlFact]
    public async Task SameRequest_DifferentSlots_SecondConfirmationGetsFriendlyOutcome()
    {
        // Force B to finish while A is saving its booking, before A rechecks the request.
        var interceptor = new OtherConfirmationFirst(async () =>
        {
            await using var other = Db();
            var result = await ConfirmService(other).ConfirmAsync(1, 1, Start.AddMinutes(20).ToString("yyyy-MM-ddTHH:mm"), "reception-b");
            Assert.Equal(ConfirmOutcomeKind.Confirmed, result.Kind);
        });
        await using var a = Db(interceptor);
        var loser = await ConfirmService(a).ConfirmAsync(1, 1, Start.ToString("yyyy-MM-ddTHH:mm"), "reception-a");
        Assert.Equal(ConfirmOutcomeKind.ConfirmedByOther, loser.Kind);
        Assert.Equal(ConfirmationService.ConfirmedByOtherMessage, loser.Message);
        await using var check = Db();
        var winner = Assert.Single(await check.Appointments.Where(x => x.Status == AppointmentStatuses.Scheduled).ToListAsync());
        Assert.Equal(1, winner.AppointmentRequestId);
        Assert.Equal(Start.AddMinutes(20), winner.StartTime);
        Assert.Empty(await check.Appointments.Where(x => x.Status == AppointmentStatuses.Cancelled && x.AppointmentRequestId != null).ToListAsync());
        Assert.Equal(AppointmentRequestStatuses.Confirmed, (await check.AppointmentRequests.SingleAsync()).Status);
        Assert.Single(await check.AuditEntries.Where(x => x.Action == AuditAction.AppointmentConfirmed).ToListAsync());
    }
    private sealed class FailCancellationAudit
            : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>>
                SavingChangesAsync(
                    DbContextEventData eventData,
                    InterceptionResult<int> result,
                    CancellationToken cancellationToken = default)
            {
                var hasCancellationAudit = eventData.Context!
                    .ChangeTracker
                    .Entries<AuditEntry>()
                    .Any(e =>
                        e.State == EntityState.Added &&
                        e.Entity.Action ==
                            AuditAction.AppointmentCancelled);

                if (hasCancellationAudit)
                {
                    throw new InvalidOperationException(
                        "Synthetic cancellation audit failure.");
                }

                return base.SavingChangesAsync(
                    eventData,
                    result,
                    cancellationToken);
            }
        }
    private sealed class OtherConfirmationFirst(Func<Task> other) : SaveChangesInterceptor
    {
        private bool done;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!done && eventData.Context!.ChangeTracker.Entries<Appointment>().Any(e => e.State == EntityState.Added))
            {
                done = true;
                await other();
            }
            return result;
        }

    }
}
