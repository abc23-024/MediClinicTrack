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
    private sealed class MovableClock : TimeProvider
    {
        // Monday 14 December 2026, 10:00 UTC
        public DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Seeding_again_on_a_later_day_leaves_one_of_each_and_one_upcoming()
    {
        using var factory = new TestAppFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();

        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        await roles.CreateAsync(new IdentityRole("Patient"));

        var facility = new Facility { Name = "Demo Clinic" };
        db.Practitioners.Add(new Practitioner { FullName = "Demo Clinician", Facility = facility, IsActive = true });
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SeedDemo:Password"] = "Demo-Pass-12345" })
            .Build();

        var clock = new MovableClock();
        var provider = new WithClock(services, new ClinicTime(clock));

        await DemoData.SeedAsync(provider, config);
        clock.Now = clock.Now.AddDays(3);
        await DemoData.SeedAsync(provider, config);

        var appointments = await db.Appointments.ToListAsync();
        var localNow = new ClinicTime(clock).GetLocalNow();

        Assert.Equal(4, appointments.Count);
        var upcoming = Assert.Single(appointments, a => a.Status == AppointmentStatuses.Scheduled);
        Assert.True(upcoming.StartTime > localNow);
    }

    // Same services, but with a clock the test controls.
    private sealed class WithClock(IServiceProvider inner, ClinicTime clock) : IServiceProvider
    {
        public object? GetService(Type type) =>
            type == typeof(ClinicTime) ? clock : inner.GetService(type);
    }
}