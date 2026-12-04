using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Models;

namespace MediClinicTrack.Data;

// Creates the roles and the first Admin account at start-up (US06 / US08).
public static class SeedData
{
    public static readonly string[] Roles = { "Patient", "Receptionist", "Clinician", "Manager", "Admin" };

    public static async Task InitialiseAsync(IServiceProvider services, IConfiguration configuration)
    {
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SeedData));

        foreach (var role in Roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                var result = await roleManager.CreateAsync(new IdentityRole(role));
                ThrowIfFailed(result, $"create role '{role}'");
            }
        }

        // US03 / Task 3.3: clinic seed data (runs even when an Admin already exists)
        await SeedClinicAsync(services.GetRequiredService<ApplicationDbContext>());

        if ((await userManager.GetUsersInRoleAsync("Admin")).Count > 0)
            return;

        // Credentials come from user secrets only, never from code.
        var email = configuration["SeedAdmin:Email"];
        var password = configuration["SeedAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "No Admin user exists and SeedAdmin:Email / SeedAdmin:Password are not set in user secrets. Skipping admin seeding.");
            return;
        }

        var admin = await userManager.FindByEmailAsync(email);
        if (admin is null)
        {
            // The seeded password lives in user secrets, so the admin must replace it at first login.
            admin = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, MustChangePassword = true };
            ThrowIfFailed(await userManager.CreateAsync(admin, password), "create the seed Admin user");
        }

        ThrowIfFailed(await userManager.AddToRoleAsync(admin, "Admin"), "add the seed user to the Admin role");
        logger.LogInformation("Seeded Admin user {Email}.", email);
    }

    // 2 facilities, 4 practitioners, Monday to Friday hours, 20-minute slots.
    // Skipped if any facility already exists, so running the app twice adds nothing.
    private static async Task SeedClinicAsync(ApplicationDbContext db)
    {
        if (await db.Facilities.AnyAsync()) return;

        var facilities = new[]
        {
            new Facility { Name = "Gaborone Community Clinic", Location = "Gaborone" },
            new Facility { Name = "Francistown Community Clinic", Location = "Francistown" }
        };
        db.Facilities.AddRange(facilities);
        await db.SaveChangesAsync();

        var practitioners = new[]
        {
            new Practitioner { FullName = "Dr Neo Sebina", Specialty = "General practice", FacilityId = facilities[0].Id },
            new Practitioner { FullName = "Dr Amogelang Phiri", Specialty = "General practice", FacilityId = facilities[0].Id },
            new Practitioner { FullName = "Dr Tumelo Kgosi", Specialty = "General practice", FacilityId = facilities[1].Id },
            new Practitioner { FullName = "Dr Lesedi Mothibi", Specialty = "General practice", FacilityId = facilities[1].Id }
        };
        db.Practitioners.AddRange(practitioners);
        await db.SaveChangesAsync();

        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        foreach (var p in practitioners)
            foreach (var day in weekdays)
                db.WorkingHours.Add(new WorkingHours
                {
                    PractitionerId = p.Id,
                    DayOfWeek = day,
                    StartTime = new TimeSpan(8, 0, 0),
                    EndTime = new TimeSpan(16, 0, 0),
                    SlotLengthMinutes = 20
                });
        await db.SaveChangesAsync();
    }

    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"Seeding failed to {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
    }
}