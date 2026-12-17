using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class DemoDataTests
{
    private const string Password = "Demo-Pass-12345";

    private sealed class MovableClock : TimeProvider
    {
        // Monday 14 December 2026, 10:00 UTC (12:00 clinic time)
        public DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Same services, but with a clock the test controls.
    private sealed class WithClock(IServiceProvider inner, ClinicTime clock) : IServiceProvider
    {
        public object? GetService(Type type) =>
            type == typeof(ClinicTime) ? clock : inner.GetService(type);
    }

    // One test's app, database, clock and the practitioner the demo data should pick.
    private sealed class Setup : IDisposable
    {
        public required TestAppFactory Factory { get; init; }
        public required IServiceScope Scope { get; init; }
        public required ApplicationDbContext Db { get; init; }
        public required MovableClock Clock { get; init; }
        public required IServiceProvider Provider { get; init; }
        public required Practitioner Expected { get; init; }

        public Task SeedAsync(string? password = Password) =>
            DemoData.SeedAsync(Provider, Config(password));

        public DateTime LocalNow => new ClinicTime(Clock).GetLocalNow();

        public void Dispose()
        {
            Scope.Dispose();
            Factory.Dispose();
        }
    }

    private static IConfiguration Config(string? password) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SeedDemo:Password"] = password })
            .Build();

    // Roles, one facility and three practitioners: one with no working hours (lowest Id),
    // one inactive with hours, and the one the demo data must pick (Mon-Fri 08:00-16:00, 20 min).
    private static async Task<Setup> CreateAsync()
    {
        var factory = new TestAppFactory();
        var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();

        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in SeedData.Roles)
            await roles.CreateAsync(new IdentityRole(role));

        var facility = new Facility { Name = "Demo Clinic" };
        var noHours = new Practitioner { FullName = "Demo No Hours", Facility = facility, IsActive = true };
        var inactive = new Practitioner { FullName = "Demo Inactive", Facility = facility, IsActive = false };
        var expected = new Practitioner { FullName = "Demo Clinician", Facility = facility, IsActive = true };
        db.Practitioners.AddRange(noHours, inactive, expected);
        await db.SaveChangesAsync();

        foreach (var p in new[] { inactive, expected })
            foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
                db.WorkingHours.Add(new WorkingHours
                {
                    PractitionerId = p.Id,
                    DayOfWeek = day,
                    StartTime = new TimeSpan(8, 0, 0),
                    EndTime = new TimeSpan(16, 0, 0),
                    SlotLengthMinutes = 20
                });
        await db.SaveChangesAsync();

        var clock = new MovableClock();
        return new Setup
        {
            Factory = factory,
            Scope = scope,
            Db = db,
            Clock = clock,
            Provider = new WithClock(services, new ClinicTime(clock)),
            Expected = expected
        };
    }

    private static Task<Appointment> ByReferenceAsync(ApplicationDbContext db, string suffix) =>
        db.Appointments.Include(a => a.AppointmentRequest)
            .SingleAsync(a => a.AppointmentRequest!.TrackingReference == "MCT-DEMO-" + suffix);

    private static async Task<int[]> CountsAsync(ApplicationDbContext db) =>
    [
        await db.Appointments.CountAsync(),
        await db.AppointmentRequests.CountAsync(),
        await db.FollowUps.CountAsync(),
        await db.Patients.CountAsync(),
        await db.Users.CountAsync(),
        await db.UserRoles.CountAsync(),
    ];

    // Munashe's test, updated for the new scenarios (6 appointments, practitioner needs hours).
    [Fact]
    public async Task Seeding_again_on_a_later_day_leaves_one_of_each_and_one_upcoming()
    {
        using var s = await CreateAsync();

        await s.SeedAsync();
        s.Clock.Now = s.Clock.Now.AddDays(3);
        await s.SeedAsync();

        s.Db.ChangeTracker.Clear();
        var appointments = await s.Db.Appointments.ToListAsync();

        Assert.Equal(6, appointments.Count);
        var upcoming = await ByReferenceAsync(s.Db, "APPT-3");
        Assert.Equal(AppointmentStatuses.Scheduled, upcoming.Status);
        Assert.True(upcoming.StartTime > s.LocalNow);
    }

    // a) every scenario exists after one run
    [Fact]
    public async Task One_run_creates_every_scenario()
    {
        using var s = await CreateAsync();
        await s.SeedAsync();
        s.Db.ChangeTracker.Clear();

        var now = s.LocalNow;
        var today = DateOnly.FromDateTime(now);
        var users = s.Provider.GetRequiredService<UserManager<ApplicationUser>>();

        // Demo staff: clinician linked to the lowest-Id active practitioner with hours.
        var clinician = await users.FindByEmailAsync("demo.clinician@example.com");
        Assert.NotNull(clinician);
        Assert.True(await users.IsInRoleAsync(clinician, "Clinician"));
        var picked = await s.Db.Practitioners.SingleAsync(p => p.Id == s.Expected.Id);
        Assert.Equal(clinician.Id, picked.ApplicationUserId);

        var reception = await users.FindByEmailAsync("demo.reception@example.com");
        var manager = await users.FindByEmailAsync("demo.manager@example.com");
        Assert.True(await users.IsInRoleAsync(reception!, "Receptionist"));
        Assert.True(await users.IsInRoleAsync(manager!, "Manager"));

        // Every appointment is with the picked practitioner.
        Assert.All(await s.Db.Appointments.ToListAsync(), a => Assert.Equal(s.Expected.Id, a.PractitionerId));

        var attended = await ByReferenceAsync(s.Db, "APPT-1");
        Assert.Equal(AppointmentStatuses.Completed, attended.Status);
        Assert.True(attended.EndTime <= now);

        var missed = await ByReferenceAsync(s.Db, "APPT-2");
        Assert.Equal(AppointmentStatuses.Missed, missed.Status);
        Assert.True(missed.EndTime <= now);

        var upcoming = await ByReferenceAsync(s.Db, "APPT-3");
        Assert.Equal(AppointmentStatuses.Scheduled, upcoming.Status);
        Assert.True(upcoming.StartTime > now);

        // Today, linked to a request, so My day shows the reason.
        var todays = await ByReferenceAsync(s.Db, "APPT-5");
        Assert.Equal(AppointmentStatuses.Scheduled, todays.Status);
        Assert.Equal(today, DateOnly.FromDateTime(todays.StartTime));
        Assert.False(string.IsNullOrEmpty(todays.AppointmentRequest!.Reason));

        // Past, still Scheduled: "Awaiting outcome".
        var awaiting = await ByReferenceAsync(s.Db, "APPT-6");
        Assert.Equal(AppointmentStatuses.Scheduled, awaiting.Status);
        Assert.True(awaiting.StartTime < now);

        // Cancelled, with no request link (task B2).
        var two = await s.Db.Patients.SingleAsync(p => p.IdNumber == "DEMO0002");
        var cancelled = await s.Db.Appointments.SingleAsync(a => a.Status == AppointmentStatuses.Cancelled);
        Assert.Null(cancelled.AppointmentRequestId);
        Assert.Equal(two.Id, cancelled.PatientId);

        // Requests that never became appointments.
        var requests = await s.Db.AppointmentRequests.ToDictionaryAsync(r => r.TrackingReference);
        Assert.Equal(AppointmentRequestStatuses.Pending, requests["MCT-DEMO-0001"].Status);
        Assert.Equal(AppointmentRequestStatuses.Cancelled, requests["MCT-DEMO-0002"].Status);
        Assert.Equal(AppointmentRequestStatuses.Declined, requests["MCT-DEMO-0003"].Status);
        Assert.Contains(requests["MCT-DEMO-0003"].DeclineReason, DeclineReasons.All);
        Assert.False(requests.ContainsKey("MCT-DEMO-APPT-4"));

        // Open follow-up on the attended appointment, asked for by the demo clinician.
        var followUp = await s.Db.FollowUps.SingleAsync();
        Assert.Equal(attended.Id, followUp.AppointmentId);
        Assert.Equal(FollowUpStatuses.Open, followUp.Status);
        Assert.Equal(clinician.Id, followUp.CreatedByUserId);
        Assert.False(string.IsNullOrEmpty(followUp.Note));
    }

    // b) twice on the same day, and again 3 days later: no row counts change
    [Fact]
    public async Task Seeding_again_never_changes_row_counts()
    {
        using var s = await CreateAsync();

        await s.SeedAsync();
        var first = await CountsAsync(s.Db);

        s.Clock.Now = s.Clock.Now.AddHours(2);
        await s.SeedAsync();
        Assert.Equal(first, await CountsAsync(s.Db));

        s.Clock.Now = s.Clock.Now.AddDays(3);
        await s.SeedAsync();
        Assert.Equal(first, await CountsAsync(s.Db));

        // On the later day, today's appointment has moved to that day.
        s.Db.ChangeTracker.Clear();
        var todays = await ByReferenceAsync(s.Db, "APPT-5");
        Assert.Equal(DateOnly.FromDateTime(s.LocalNow), DateOnly.FromDateTime(todays.StartTime));
    }

    // c) no password -> nothing seeded
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task No_password_seeds_nothing(string? password)
    {
        using var s = await CreateAsync();

        await s.SeedAsync(password);

        var counts = await CountsAsync(s.Db);
        Assert.All(counts, count => Assert.Equal(0, count));
        Assert.Null((await s.Db.Practitioners.SingleAsync(p => p.Id == s.Expected.Id)).ApplicationUserId);
    }

    // d) an already-linked practitioner is not relinked
    [Fact]
    public async Task Already_linked_practitioner_is_not_relinked()
    {
        using var s = await CreateAsync();
        var users = s.Provider.GetRequiredService<UserManager<ApplicationUser>>();

        var existing = new ApplicationUser { UserName = "other.clinician@example.com", Email = "other.clinician@example.com" };
        Assert.True((await users.CreateAsync(existing, Password)).Succeeded);
        await users.AddToRoleAsync(existing, "Clinician");
        s.Expected.ApplicationUserId = existing.Id;
        await s.Db.SaveChangesAsync();

        await s.SeedAsync();
        s.Db.ChangeTracker.Clear();

        var picked = await s.Db.Practitioners.SingleAsync(p => p.Id == s.Expected.Id);
        Assert.Equal(existing.Id, picked.ApplicationUserId);

        var demo = await users.FindByEmailAsync("demo.clinician@example.com");
        Assert.NotNull(demo);
        Assert.False(await s.Db.Practitioners.AnyAsync(p => p.ApplicationUserId == demo.Id));
    }

    // Existing Receptionist / Manager accounts mean no demo reception / manager account.
    [Fact]
    public async Task Existing_reception_and_manager_accounts_mean_no_demo_ones()
    {
        using var s = await CreateAsync();
        var users = s.Provider.GetRequiredService<UserManager<ApplicationUser>>();
        foreach (var (email, role) in new[] { ("staff.reception@example.com", "Receptionist"), ("staff.manager@example.com", "Manager") })
        {
            var user = new ApplicationUser { UserName = email, Email = email };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            await users.AddToRoleAsync(user, role);
        }

        await s.SeedAsync();

        Assert.Null(await users.FindByEmailAsync("demo.reception@example.com"));
        Assert.Null(await users.FindByEmailAsync("demo.manager@example.com"));
    }

    // e) every seeded appointment time is a real slot from SlotService
    [Fact]
    public async Task Every_seeded_appointment_is_a_real_slot()
    {
        using var s = await CreateAsync();
        await s.SeedAsync();
        s.Db.ChangeTracker.Clear();

        var slots = ActivatorUtilities.CreateInstance<SlotService>(s.Provider);
        var appointments = await s.Db.Appointments.ToListAsync();
        Assert.Equal(6, appointments.Count);

        foreach (var a in appointments)
        {
            var day = await slots.GetDailySlotsAsync(a.PractitionerId, DateOnly.FromDateTime(a.StartTime));
            Assert.Contains(day, slot => slot.StartTime == a.StartTime && slot.EndTime == a.EndTime);
        }
    }

    private static Task SeedReviewAsync(Setup s) =>
        DemoData.SeedAsync(s.Provider, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedDemo:Password"] = Password,
                ["SeedDemo:ReviewRecords"] = "true"
            })
            .Build());

    // The clock starts on a Monday, so yesterday is a Sunday with no working hours.
    [Fact]
    public async Task Review_records_are_skipped_when_yesterday_has_no_slots()
    {
        using var s = await CreateAsync();

        await SeedReviewAsync(s);

        Assert.False(await s.Db.AppointmentRequests.AnyAsync(r => r.TrackingReference.StartsWith("MCT-DEMO-Y")));
        Assert.Equal(6, await s.Db.Appointments.CountAsync());
    }

    [Fact]
    public async Task Review_records_are_on_yesterday_and_not_repeated()
    {
        using var s = await CreateAsync();
        s.Clock.Now = s.Clock.Now.AddDays(1);
        var yesterday = DateOnly.FromDateTime(s.LocalNow).AddDays(-1);

        await SeedReviewAsync(s);
        var first = await CountsAsync(s.Db);
        await SeedReviewAsync(s);

        Assert.Equal(first, await CountsAsync(s.Db));
        foreach (var number in new[] { 1, 2, 3 })
        {
            var appointment = await ByReferenceAsync(s.Db, $"Y{yesterday:yyyyMMdd}-{number}");
            Assert.Equal(yesterday, DateOnly.FromDateTime(appointment.StartTime));
        }
    }
}