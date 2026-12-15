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

        var past = Weekday(today.AddDays(-1), -1).AddHours(9);
        var future = Weekday(today, 1).AddHours(14);

        await BookAsync(db, clock, one, practitioner, "APPT-1", past, -1, AppointmentStatuses.Completed);
        await BookAsync(db, clock, two, practitioner, "APPT-2", past.AddHours(1), -1, AppointmentStatuses.Missed);
        await BookAsync(db, clock, one, practitioner, "APPT-3", future, 1, AppointmentStatuses.Scheduled);
        await BookAsync(db, clock, two, practitioner, "APPT-4", future.AddHours(1), 1, AppointmentStatuses.Cancelled);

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

    // Returns the first slot at or after "start" that is free. For future fixtures
    // (step 1) it must also be later than now.
    private static async Task<DateTime> FreeSlotAsync(
        ApplicationDbContext db, int practitionerId, DateTime start, int step, DateTime now)
    {
        while ((step > 0 && start <= now) ||
            await db.Appointments.AnyAsync(a =>
                a.PractitionerId == practitionerId &&
                a.StartTime == start &&
                a.Status != AppointmentStatuses.Cancelled))
        {
            start = start.Hour < 16
                ? start.AddHours(1)
                : Weekday(start.Date.AddDays(step), step).AddHours(9);
        }

        return start;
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

    // Each demo appointment is identified by the tracking reference of its own demo
    // request, not by its time, so seeding on a later day never adds a second copy.
    private static async Task BookAsync(
        ApplicationDbContext db,
        ClinicTime clock,
        Patient patient,
        Practitioner practitioner,
        string suffix,
        DateTime start,
        int step,
        string status)
    {
        var reference = Prefix + suffix;
        var now = clock.GetLocalNow();

        var existing = await db.Appointments
            .Include(a => a.AppointmentRequest)
            .FirstOrDefaultAsync(a => a.AppointmentRequest != null &&
                a.AppointmentRequest.TrackingReference == reference);

        if (existing is not null)
        {
            // Only move the upcoming fixture, and only if nobody has changed it.
            if (status != AppointmentStatuses.Scheduled ||
                existing.Status != AppointmentStatuses.Scheduled ||
                existing.StartTime > now)
                return;

            existing.StartTime = await FreeSlotAsync(db, existing.PractitionerId, start, step, now);
            existing.EndTime = existing.StartTime.AddMinutes(20);
            existing.AppointmentRequest!.TargetDate = DateOnly.FromDateTime(existing.StartTime);
        }
        else
        {
            start = await FreeSlotAsync(db, practitioner.Id, start, step, now);

            db.Appointments.Add(new Appointment
            {
                PatientId = patient.Id,
                PractitionerId = practitioner.Id,
                StartTime = start,
                EndTime = start.AddMinutes(20),
                Status = status,
                AppointmentRequest = new AppointmentRequest
                {
                    TrackingReference = reference,
                    Status = AppointmentRequestStatuses.Confirmed,
                    FacilityId = practitioner.FacilityId,
                    TargetDate = DateOnly.FromDateTime(start),
                    Reason = "Synthetic demo request",
                    PatientId = patient.Id,
                    CreatedAt = clock.GetUtcNow()
                }
            });
        }

        // Save now so the next free-slot check can see this one.
        await db.SaveChangesAsync();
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