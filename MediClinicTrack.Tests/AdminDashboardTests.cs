using System.Net;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// GET /Admin: only the Admin role may open it.
public class AdminDashboardTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public AdminDashboardTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task Admin_CanOpenDashboard()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Admin");

        var response = await client.GetAsync("/Admin");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Admin dashboard", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync("/Admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/Admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Dashboard_ListsStaff_WithTheirStatus()
    {
        var active = await TestUsers.CreateAsync(_factory, "Clinician");
        var deactivated = await TestUsers.CreateAsync(_factory, "Receptionist", isActive: false);
        var patient = await TestUsers.CreateAsync(_factory, "Patient");
        var client = await TestUsers.SignedInClientAsync(_factory, "Admin");

        var html = await client.GetStringAsync("/Admin");

        Assert.Contains(active, html);
        Assert.Contains(deactivated, html);
        Assert.Contains("Deactivated", html);
        Assert.DoesNotContain(patient, html);   // patients are counted, never listed here
    }

    [Fact]
    public async Task Dashboard_ShowsNewStaffWhoMustSetPassword()
    {
        var email = await TestUsers.CreateAsync(_factory, "Manager");
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email);
            user!.MustChangePassword = true;
            await users.UpdateAsync(user);
        }
        var client = await TestUsers.SignedInClientAsync(_factory, "Admin");

        var html = await client.GetStringAsync("/Admin");

        Assert.Contains("Must set password", html);
    }

    [Fact]
    public async Task AfterLogin_AdminIsForwardedToAdminDashboard()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Admin");

        var response = await client.GetAsync("/Dashboard");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin", response.Headers.Location!.OriginalString);
    }
}
