
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Data;

public static class DemoData
{
    private const string Prefix = "MCT-DEMO-";

    public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration)
    {
        var password = configuration["SeedDemo:Password"];
        if (string.IsNullOrWhiteSpace(password)) return;

        var db = services.GetRequiredService<ApplicationDbContext>();

        var practitioner = await db.Practitioners
            .Where(p => p.IsActive)
            .OrderBy(p => p.Id)
            .FirstOrDefaultAsync();

        if (practitioner is null) return;

        // Link the demo clinician account to this active practitioner
        // (the active practitioner with the lowest database ID).
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var clock = services.GetRequiredService<ClinicTime>();
        var today = clock.GetLocalNow().Date;

        var one = await PatientAsync(db, users, password, 1, "Demo Patient One");
        var two = await PatientAsync(db, users, password, 2, "Demo Patient Two");

        var past = Weekday(today.AddDays(-1), -1);
        var futureSlots = FutureWeekdaySlots(clock.GetLocalNow());

        await BookAsync(db, one, practitioner.Id, past.AddHours(9), AppointmentStatuses.Completed);
        await BookAsync(db, two, practitioner.Id, past.AddHours(10), AppointmentStatuses.Missed);
        await BookAsync(db, one, practitioner.Id, futureSlots.First, AppointmentStatuses.Scheduled);
        await BookAsync(db, two, practitioner.Id, futureSlots.Second, AppointmentStatuses.Cancelled);

        var target = DateOnly.FromDateTime(Weekday(today.AddDays(7), 1));

        await AddRequestAsync(db, clock, one, practitioner.FacilityId,
            target, "0001", AppointmentRequestStatuses.Pending);

        await AddRequestAsync(db, clock, two, practitioner.FacilityId,
            target, "0002", AppointmentRequestStatuses.Cancelled);

        await db.SaveChangesAsync();
    }

    private static DateTime Weekday(DateTime date, int step)
    {
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            date = date.AddDays(step);

        return date;
    }

    private static (DateTime First, DateTime Second) FutureWeekdaySlots(DateTimeOffset now)
    {
        var date = Weekday(now.Date, 1);

        var first = date.AddHours(14);
        var second = date.AddHours(15);

        if (now.DateTime < first)
            return (first, second);

        if (now.DateTime < second)
            return (second, second.AddHours(1));

        date = Weekday(date.AddDays(1), 1);

        return (date.AddHours(14), date.AddHours(15));
    }

    private static async Task<Patient> PatientAsync(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        string password,
        int number,
        string name)
    {
        var email = $"demo.patient{number}@example.com";
        var user = await users.FindByEmailAsync(email);

        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true
            };

            Check(await users.CreateAsync(user, password));
            Check(await users.AddToRoleAsync(user, "Patient"));
        }

        var patient = await db.Patients
            .FirstOrDefaultAsync(p => p.ApplicationUserId == user.Id);

        if (patient is null)
        {
            patient = new Patient
            {
                FullName = name,
                IdType = "Passport",
                IdNumber = $"DEMO000{number}",
                DateOfBirth = new DateOnly(1990, 1, number),
                ApplicationUserId = user.Id
            };

            db.Patients.Add(patient);
            await db.SaveChangesAsync();
        }

        return patient;
    }

    private static async Task BookAsync(
        ApplicationDbContext db,
        Patient patient,
        int practitionerId,
        DateTime start,
        string status)
    {
        if (await db.Appointments.AnyAsync(a =>
            a.PatientId == patient.Id &&
            a.PractitionerId == practitionerId &&
            a.StartTime == start))
            return;

        db.Appointments.Add(new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status
        });
    }

    private static async Task AddRequestAsync(
        ApplicationDbContext db,
        ClinicTime clock,
        Patient patient,
        int facilityId,
        DateOnly target,
        string suffix,
        string status)
    {
        var reference = Prefix + suffix;

        if (await db.AppointmentRequests.AnyAsync(r =>
            r.TrackingReference == reference))
            return;

        db.AppointmentRequests.Add(new AppointmentRequest
        {
            TrackingReference = reference,
            Status = status,
            FacilityId = facilityId,
            TargetDate = target,
            Reason = "Synthetic demo request",
            PatientId = patient.Id,
            CreatedAt = clock.GetUtcNow()
        });
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                "Demo seeding failed: " +
                string.Join("; ", result.Errors.Select(e => e.Description)));
    }
}
