using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Helpers for tests that need a signed-in user. All data is synthetic.
public static class TestUsers
{
    // Long enough (10+), has upper/lower/digit, and is not on the common-password list.
    public const string Password = "Synthetic-Test-Pass-42";

    // Creates a user (and the role, because tests skip start-up seeding). Returns the email.
    public static async Task<string> CreateAsync(TestAppFactory factory, string role, bool isActive = true)
    {
        using var scope = factory.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));

        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@example.test";
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, IsActive = isActive };

        var created = await users.CreateAsync(user, Password);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return email;
    }

    // Tests skip start-up seeding, so create a role before a page needs it.
    public static async Task EnsureRoleAsync(TestAppFactory factory, string role)
    {
        using var scope = factory.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));
    }

    // Creates a Patient-role account plus its linked Patient record (synthetic values).
    public static async Task<string> CreatePatientAsync(TestAppFactory factory, string fullName, string idNumber)
    {
        var email = await CreateAsync(factory, "Patient");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = db.Users.Single(u => u.Email == email);

        db.Patients.Add(new MediClinicTrack.Models.Patient
        {
            FullName = fullName,
            IdType = "Passport",
            IdNumber = idNumber,
            DateOfBirth = new DateOnly(1990, 1, 15),
            ApplicationUserId = user.Id
        });
        await db.SaveChangesAsync();
        return email;
    }

    // A client that does not follow redirects, so tests can check where it is sent.
    public static HttpClient CreateClient(TestAppFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    // Posts the real login form (with its anti-forgery token) and returns the response.
    public static async Task<HttpResponseMessage> LogInAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetAsync("/Identity/Account/Login");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = AntiforgeryToken(await page.Content.ReadAsStringAsync());

        return await client.PostAsync("/Identity/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = password,
            ["__RequestVerificationToken"] = token
        }));
    }

    // Creates a user in the role and returns a client already signed in as them.
    public static async Task<HttpClient> SignedInClientAsync(TestAppFactory factory, string role)
    {
        var email = await CreateAsync(factory, role);
        var client = CreateClient(factory);
        var response = await LogInAsync(client, email, Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    public static string AntiforgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        Assert.True(match.Success, "No anti-forgery token found in the page.");
        return match.Groups[1].Value;
    }
}
