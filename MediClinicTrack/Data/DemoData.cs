using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Data;

// Task F3: synthetic demo data for Development only (Program.cs calls it after SeedData).
// Runs only when SeedDemo:Password is set in user secrets. Every row is found again by a
// stable key (an MCT-DEMO- request reference, a demo e-mail, or the rule in
// CancelledAsync), so starting the app again on any day never adds copies.
// The exception is the optional review records (SeedDemo:ReviewRecords = true), which are
// added once per day and dated the day before.
public static class DemoData
{
    private const string Prefix = "MCT-DEMO-";
    private const string ClinicianEmail = "demo.clinician@example.com";
    private const string ReceptionEmail = "demo.reception@example.com";
    private const string ManagerEmail = "demo.manager@example.com";

    // How many days to look forward or back for a usable slot before giving up.
    private const int SearchDays = 60;

    public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration)
    {
        var password = configuration["SeedDemo:Password"];
        if (string.IsNullOrWhiteSpace(password)) return;

        var db = services.GetRequiredService<ApplicationDbContext>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoData));

        // The active practitioner with the lowest database ID that has working hours.
        // Without working hours there are no slots, so nothing can be booked.
        var practitioner = await db.Practitioners
            .Where(p => p.IsActive && db.WorkingHours.Any(w => w.PractitionerId == p.Id))
            .OrderBy(p => p.Id)
            .FirstOrDefaultAsync();

        if (practitioner is null)
        {
            logger.LogWarning("Demo data skipped: no active practitioner has working hours.");
            return;
        }

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var clock = services.GetRequiredService<ClinicTime>();
        // Built from the same services, so it uses the same clock as this method.
        var slots = ActivatorUtilities.CreateInstance<SlotService>(services);
        var now = clock.GetLocalNow();
        var today = DateOnly.FromDateTime(now);

        // Demo staff. The clinician is linked to the practitioner only if it has no account yet.
        var clinician = await UserAsync(users, password, ClinicianEmail, "Clinician");
        await LinkClinicianAsync(db, practitioner, clinician, logger);
        await StaffIfRoleEmptyAsync(users, password, ReceptionEmail, "Receptionist", logger);
        await StaffIfRoleEmptyAsync(users, password, ManagerEmail, "Manager", logger);

        var one = await PatientAsync(db, users, password, 1, "Demo Patient One");
        var two = await PatientAsync(db, users, password, 2, "Demo Patient Two");

        var context = new SlotContext(db, slots, clock, practitioner, logger);
        var yesterday = today.AddDays(-1);

        // Past appointments: they never move once created.
        var attended = await BookAsync(context, one, "APPT-1", AppointmentStatuses.Completed,
            Past(yesterday, new TimeSpan(9, 0, 0)), _ => false);
        await BookAsync(context, two, "APPT-2", AppointmentStatuses.Missed,
            Past(yesterday, new TimeSpan(10, 0, 0)), _ => false);
        // Started but no outcome recorded: My day shows "Awaiting outcome".
        await BookAsync(context, one, "APPT-6", AppointmentStatuses.Scheduled,
            Past(yesterday, new TimeSpan(11, 0, 0)), _ => false);

        // Upcoming appointment: moved forward once its time has passed.
        await BookAsync(context, one, "APPT-3", AppointmentStatuses.Scheduled,
            Future(today.AddDays(1), new TimeSpan(14, 0, 0)), a => a.StartTime <= now);

        // Today's appointment, so My day has a row with a reason. Moved to today on a later day.
        await BookAsync(context, two, "APPT-5", AppointmentStatuses.Scheduled,
            Future(today, TimeSpan.Zero, logIfNotToday: true), a => DateOnly.FromDateTime(a.StartTime) < today);

        await CancelledAsync(context, two, Future(today.AddDays(1), new TimeSpan(15, 0, 0)));

        if (attended is not null)
            await FollowUpAsync(db, clock, attended, clinician, today);

        // Review demo: records dated the day before. Off unless switched on in user secrets.
        if (configuration["SeedDemo:ReviewRecords"] == "true")
        {
            var stamp = yesterday.ToString("yyyyMMdd");
            var done = await BookAsync(context, one, $"Y{stamp}-1", AppointmentStatuses.Completed,
                Past(yesterday, new TimeSpan(13, 0, 0)) with { ExactDay = true }, _ => false);
            await BookAsync(context, two, $"Y{stamp}-2", AppointmentStatuses.Missed,
                Past(yesterday, new TimeSpan(14, 0, 0)) with { ExactDay = true }, _ => false);
            await BookAsync(context, one, $"Y{stamp}-3", AppointmentStatuses.Scheduled,
                Past(yesterday, new TimeSpan(15, 0, 0)) with { ExactDay = true }, _ => false);

            if (done is not null && !await db.FollowUps.AnyAsync(f => f.AppointmentId == done.Id))
            {
                db.FollowUps.Add(new FollowUp
                {
                    AppointmentId = done.Id,
                    DueBy = yesterday,
                    Status = FollowUpStatuses.Open,
                    CreatedAt = clock.GetUtcNow(),
                    CreatedByUserId = clinician.Id
                });
                await db.SaveChangesAsync();
            }
        }

        var target = DateOnly.FromDateTime(Weekday(today.AddDays(7).ToDateTime(TimeOnly.MinValue)));

        await AddRequestAsync(db, clock, one, practitioner.FacilityId,
            target, "0001", AppointmentRequestStatuses.Pending);

        await AddRequestAsync(db, clock, two, practitioner.FacilityId,
            target, "0002", AppointmentRequestStatuses.Cancelled);

        await AddRequestAsync(db, clock, one, practitioner.FacilityId,
            target, "0003", AppointmentRequestStatuses.Declined, DeclineReasons.NoSuitableSlot);

        await db.SaveChangesAsync();
    }

    private sealed record SlotContext(
        ApplicationDbContext Db,
        SlotService Slots,
        ClinicTime Clock,
        Practitioner Practitioner,
        ILogger Logger);

    // Where to look for a slot: start day, direction, preferred time of day, which slots count.
    private sealed record SlotSearch(
        DateOnly From,
        int Step,
        TimeSpan Preferred,
        bool Past,
        bool LogIfNotToday = false,
        bool ExactDay = false);

    private static SlotSearch Past(DateOnly from, TimeSpan preferred) => new(from, -1, preferred, true);

    private static SlotSearch Future(DateOnly from, TimeSpan preferred, bool logIfNotToday = false) =>
        new(from, 1, preferred, false, logIfNotToday);

    private static DateTime Weekday(DateTime date)
    {
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            date = date.AddDays(1);

        return date;
    }

    // A real slot from SlotService: for the past, one that has ended and is not booked;
    // for the future, a free one. The first at or after the preferred time, else the day's first.
    private static async Task<ScheduleSlot?> FindSlotAsync(SlotContext c, SlotSearch search)
    {
        var now = c.Clock.GetLocalNow();
        var day = search.From;
        var days = search.ExactDay ? 1 : SearchDays;

        for (var i = 0; i < days; i++, day = day.AddDays(search.Step))
        {
            var usable = (await c.Slots.GetDailySlotsAsync(c.Practitioner.Id, day))
                .Where(s => search.Past
                    ? s.Status != SlotStatus.Booked && s.EndTime <= now
                    : s.Status == SlotStatus.Free)
                .ToList();

            if (usable.Count == 0) continue;

            if (search.LogIfNotToday && day != search.From)
                c.Logger.LogInformation(
                    "Demo data: no free slot left on {Today}; today's demo appointment is on {Day}.",
                    search.From, day);

            return usable.FirstOrDefault(s => s.StartTime.TimeOfDay >= search.Preferred) ?? usable[0];
        }

        c.Logger.LogWarning(
            "Demo data: no usable slot for practitioner {PractitionerId} within {Days} days of {From}.",
            c.Practitioner.Id, days, search.From);
        return null;
    }

    private static async Task<ApplicationUser> UserAsync(
        UserManager<ApplicationUser> users, string password, string email, string role)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is not null) return user;

        // Development-only demo accounts share the demo password, so they are not asked to
        // change it at first login (MustChangePassword stays false).
        user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        Check(await users.CreateAsync(user, password));
        Check(await users.AddToRoleAsync(user, role));
        return user;
    }

    private static async Task LinkClinicianAsync(
        ApplicationDbContext db, Practitioner practitioner, ApplicationUser clinician, ILogger logger)
    {
        if (practitioner.ApplicationUserId == clinician.Id) return;

        if (practitioner.ApplicationUserId is not null)
        {
            logger.LogInformation(
                "Demo data: practitioner {PractitionerId} already has a linked account; {Email} was not linked.",
                practitioner.Id, ClinicianEmail);
            return;
        }

        // An account links to one practitioner at most.
        if (await db.Practitioners.AnyAsync(p => p.ApplicationUserId == clinician.Id))
        {
            logger.LogInformation(
                "Demo data: {Email} is already linked to another practitioner; left as it is.", ClinicianEmail);
            return;
        }

        practitioner.ApplicationUserId = clinician.Id;
        await db.SaveChangesAsync();
    }

    private static async Task StaffIfRoleEmptyAsync(
        UserManager<ApplicationUser> users, string password, string email, string role, ILogger logger)
    {
        if ((await users.GetUsersInRoleAsync(role)).Count > 0) return;

        if (await users.FindByEmailAsync(email) is not null)
        {
            logger.LogInformation(
                "Demo data: no {Role} account exists but {Email} is taken; no account added.", role, email);
            return;
        }

        await UserAsync(users, password, email, role);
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
    // "isStale" says when an existing fixture should move to a new slot; it only moves
    // while it is still Scheduled (nobody has recorded an outcome).
    private static async Task<Appointment?> BookAsync(
        SlotContext c,
        Patient patient,
        string suffix,
        string status,
        SlotSearch search,
        Func<Appointment, bool> isStale)
    {
        var reference = Prefix + suffix;

        var existing = await c.Db.Appointments
            .Include(a => a.AppointmentRequest)
            .FirstOrDefaultAsync(a => a.AppointmentRequest != null &&
                a.AppointmentRequest.TrackingReference == reference);

        if (existing is not null)
        {
            if (status != AppointmentStatuses.Scheduled ||
                existing.Status != AppointmentStatuses.Scheduled ||
                !isStale(existing))
                return existing;

            var moved = await FindSlotAsync(c, search);
            if (moved is null) return existing;

            existing.PractitionerId = moved.PractitionerId;
            existing.StartTime = moved.StartTime;
            existing.EndTime = moved.EndTime;
            existing.AppointmentRequest!.TargetDate = DateOnly.FromDateTime(moved.StartTime);
            await c.Db.SaveChangesAsync();
            return existing;
        }

        var slot = await FindSlotAsync(c, search);
        if (slot is null) return null;

        var appointment = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = slot.PractitionerId,
            StartTime = slot.StartTime,
            EndTime = slot.EndTime,
            Status = status,
            AppointmentRequest = new AppointmentRequest
            {
                TrackingReference = reference,
                Status = AppointmentRequestStatuses.Confirmed,
                FacilityId = slot.FacilityId,
                TargetDate = DateOnly.FromDateTime(slot.StartTime),
                Reason = "Synthetic demo request",
                PatientId = patient.Id,
                CreatedAt = c.Clock.GetUtcNow()
            }
        };
        c.Db.Appointments.Add(appointment);

        // Save now so the next slot search sees this one as booked.
        await c.Db.SaveChangesAsync();
        return appointment;
    }

    // A cancelled appointment never keeps a request link (task B2), so it cannot be found by
    // a request reference. Its stable key is: demo patient two's cancelled appointment with no
    // request. Demo patient two is a demo-only account, so nothing else matches that.
    private static async Task CancelledAsync(SlotContext c, Patient patient, SlotSearch search)
    {
        // Databases seeded before this rule hold MCT-DEMO-APPT-4: a cancelled appointment that
        // kept its request. Unlink it once; it then matches the key below, so no copy is added.
        var legacyReference = Prefix + "APPT-4";
        var legacy = await c.Db.AppointmentRequests
            .FirstOrDefaultAsync(r => r.TrackingReference == legacyReference);
        if (legacy is not null)
        {
            var linked = await c.Db.Appointments.FirstOrDefaultAsync(a => a.AppointmentRequestId == legacy.Id);
            if (linked is not null && linked.Status == AppointmentStatuses.Cancelled)
            {
                linked.AppointmentRequestId = null;
                linked.AppointmentRequest = null;
                legacy.Status = AppointmentRequestStatuses.Cancelled;
                await c.Db.SaveChangesAsync();
            }
        }

        if (await c.Db.Appointments.AnyAsync(a =>
                a.PatientId == patient.Id &&
                a.Status == AppointmentStatuses.Cancelled &&
                a.AppointmentRequestId == null))
            return;

        var slot = await FindSlotAsync(c, search);
        if (slot is null) return;

        c.Db.Appointments.Add(new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = slot.PractitionerId,
            StartTime = slot.StartTime,
            EndTime = slot.EndTime,
            Status = AppointmentStatuses.Cancelled
        });
        await c.Db.SaveChangesAsync();
    }

    // An open follow-up on the attended appointment. One per appointment (unique AppointmentId).
    private static async Task FollowUpAsync(
        ApplicationDbContext db, ClinicTime clock, Appointment attended, ApplicationUser clinician, DateOnly today)
    {
        if (attended.Status != AppointmentStatuses.Completed) return;
        if (await db.FollowUps.AnyAsync(f => f.AppointmentId == attended.Id)) return;

        db.FollowUps.Add(new FollowUp
        {
            AppointmentId = attended.Id,
            DueBy = today.AddDays(14),
            Note = "Synthetic demo note: book a review visit.",
            Status = FollowUpStatuses.Open,
            CreatedAt = clock.GetUtcNow(),
            CreatedByUserId = clinician.Id
        });
        await db.SaveChangesAsync();
    }

    private static async Task AddRequestAsync(
        ApplicationDbContext db,
        ClinicTime clock,
        Patient patient,
        int facilityId,
        DateOnly target,
        string suffix,
        string status,
        string? declineReason = null)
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
            DeclineReason = declineReason,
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