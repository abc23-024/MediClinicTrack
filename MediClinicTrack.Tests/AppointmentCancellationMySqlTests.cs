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
