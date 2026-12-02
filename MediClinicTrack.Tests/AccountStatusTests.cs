using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// POST /Admin/Deactivate/{id} and /Admin/Reactivate/{id}: Admin only. Accounts are never deleted.
public class AccountStatusTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public AccountStatusTests(TestAppFactory factory) => _factory = factory;

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
        return user!;
    }

    // Posts to /Admin/{action}/{id} with the anti-forgery token from the Admin dashboard.
    private static async Task<HttpResponseMessage> PostAsync(HttpClient admin, string action, string userId)
    {
        var token = TestUsers.AntiforgeryToken(await admin.GetStringAsync("/Admin"));
        return await admin.PostAsync($"/Admin/{action}/{userId}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
    }

    [Fact]
    public async Task Admin_CanDeactivateStaff_AndTheyAreSignedOutAtOnce()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        var clinician = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(clinician, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.OK, (await clinician.GetAsync("/Clinician")).StatusCode);

        var admin = await TestUsers.SignedInClientAsync(_factory, "Admin");
        var response = await PostAsync(admin, "Deactivate", (await FindAsync(email)).Id);

        Assert.Equal("/Admin", response.Headers.Location!.OriginalString);
        Assert.False((await FindAsync(email)).IsActive);

        // The clinician's existing session stops working on their very next request.
        var next = await clinician.GetAsync("/Clinician");
        Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", next.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Deactivate_ShowsMessage_AndReactivateButton()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var admin = await TestUsers.SignedInClientAsync(_factory, "Admin");

        await PostAsync(admin, "Deactivate", (await FindAsync(email)).Id);
        var html = await admin.GetStringAsync("/Admin");

        Assert.Contains($"{email} has been deactivated", html);
        Assert.Contains($"Reactivate<span class=\"visually-hidden\"> {email}</span>", html);
    }

    [Fact]
    public async Task Admin_CanReactivate_AndUserCanLogInAgain()
    {
        var email = await TestUsers.CreateAsync(_factory, "Manager", isActive: false);
        var admin = await TestUsers.SignedInClientAsync(_factory, "Admin");

        await PostAsync(admin, "Reactivate", (await FindAsync(email)).Id);

        Assert.True((await FindAsync(email)).IsActive);
        var login = await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
    }

    [Fact]
    public async Task Admin_CannotDeactivateOwnAccount()
    {
        var adminEmail = await TestUsers.CreateAsync(_factory, "Admin");
        var admin = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(admin, adminEmail, TestUsers.Password);

        await PostAsync(admin, "Deactivate", (await FindAsync(adminEmail)).Id);

        Assert.True((await FindAsync(adminEmail)).IsActive);
        Assert.Contains("You cannot deactivate your own account.", await admin.GetStringAsync("/Admin"));
    }

    [Fact]
    public async Task LastActiveAdmin_CannotBeDeactivated()
    {
        // Fresh database, so this Admin really is the only one.
        using var factory = new TestAppFactory();
        var email = await TestUsers.CreateAsync(factory, "Admin");
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var service = scope.ServiceProvider.GetRequiredService<StaffAccountService>();
        var onlyAdmin = await users.FindByEmailAsync(email);

        var result = await service.SetActiveAsync(onlyAdmin!.Id, false, currentAdminId: "someone-else");

        Assert.False(result.Succeeded);
        Assert.Equal("You cannot deactivate the last active Admin.", result.Message);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_CannotDeactivate(string role)
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.PostAsync($"/Admin/Deactivate/{(await FindAsync(target)).Id}",
            new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await FindAsync(target)).IsActive);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");

        var response = await TestUsers.CreateClient(_factory).PostAsync(
            $"/Admin/Deactivate/{(await FindAsync(target)).Id}", new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.True((await FindAsync(target)).IsActive);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }
}
