using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Security;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MediClinicTrack.Tests;

// The one-time link a new staff member uses to set their own password.
public class SetPasswordLinkTests : IClassFixture<TestAppFactory>
{
    private const string NewPassword = "Brand-New-Staff-Pass-77";
    private readonly TestAppFactory _factory;

    public SetPasswordLinkTests(TestAppFactory factory) => _factory = factory;

    private static string NewSurname() =>
        "Link" + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(8).ToArray());

    private async Task<HttpClient> AdminAsync()
    {
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(_factory, role);
        return await TestUsers.SignedInClientAsync(_factory, "Admin");
    }

    [Fact]
    public void Link_LastsFifteenMinutes()
    {
        var options = _factory.Services.GetRequiredService<IOptions<SetPasswordTokenProviderOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(15), options.TokenLifespan);
    }

    [Fact]
    public async Task ValidLink_ShowsWhoTheAccountIsFor()
    {
        var surname = NewSurname();
        var (email, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", surname);

        var html = await TestUsers.CreateClient(_factory).GetStringAsync(link);

        Assert.Contains("Set your password", html);
        Assert.Contains($"Kagiso {surname}", html);
        Assert.Contains(email, html);
    }

    [Fact]
    public async Task SettingPassword_ThenLoggingIn_GoesStraightToDashboard()
    {
        var (email, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", NewSurname());
        var staff = TestUsers.CreateClient(_factory);

        var set = await StaffFlow.SetPasswordAsync(staff, link, NewPassword);

        Assert.Equal(HttpStatusCode.Redirect, set.StatusCode);
        Assert.Equal("/Identity/Account/Login", set.Headers.Location!.OriginalString);
        Assert.Contains("Your password is set.", await staff.GetStringAsync("/Identity/Account/Login"));

        var login = await TestUsers.LogInAsync(staff, email, NewPassword);
        Assert.Equal("/Dashboard", login.Headers.Location!.OriginalString);
        // Not sent to Change password: MustChangePassword was cleared.
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/Clinician")).StatusCode);
    }

    // ---------- Links on https://localhost (moved here from the removed TunnelLinkTests) ----------

    [Fact]
    public async Task Link_PointsAtLocalhost_AndWorks()
    {
        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", NewSurname());

        Assert.StartsWith("https://localhost/Identity/Account/SetPassword?userId=", link);
        var set = await StaffFlow.SetPasswordAsync(TestUsers.CreateClient(_factory), link, NewPassword);
        Assert.Equal("/Identity/Account/Login", set.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task OnLocalhost_AdminIsWarnedLinkWorksOnThisComputerOnly()
    {
        var admin = await AdminAsync();
        var created = await StaffFlow.PostFormAsync(admin, "/Admin/CreateStaff", new Dictionary<string, string>
        {
            ["FirstName"] = "Kagiso",
            ["Surname"] = NewSurname(),
            ["Role"] = "Clinician"
        });

        var html = await admin.GetStringAsync(created.Headers.Location!.OriginalString);

        Assert.Contains("id=\"local-link-warning\"", html);
        Assert.Contains("This link only works on this computer.", html);
    }

    [Theory]
    [InlineData("https://localhost:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://127.0.0.1:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://[::1]:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://clinic.example.org/Identity/Account/SetPassword?userId=1", false)]
    [InlineData(null, false)]
    public void LinkWorksOnThisComputerOnly_SpotsLocalAddresses(string? link, bool expected)
    {
        var model = new MediClinicTrack.Models.SetupLinkViewModel { Link = link };

        Assert.Equal(expected, model.LinkWorksOnThisComputerOnly);
    }

    [Fact]
    public async Task Link_WorksOnlyOnce()
    {
        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Receptionist", NewSurname());
        await StaffFlow.SetPasswordAsync(TestUsers.CreateClient(_factory), link, NewPassword);

        var again = await TestUsers.CreateClient(_factory).GetStringAsync(link);

        Assert.Contains("This link has expired", again);
    }

    [Fact]
    public async Task MakingANewLink_CancelsTheOldOne()
    {
        var admin = await AdminAsync();
        var (_, oldLink, setupPage) = await StaffFlow.CreateWithLinkAsync(admin, "Manager", NewSurname());

        var token = TestUsers.AntiforgeryToken(await admin.GetStringAsync(setupPage));
        var id = setupPage.Split('/').Last();
        await admin.PostAsync($"/Admin/NewSetupLink/{id}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        var newLink = StaffFlow.ReadLink(await admin.GetStringAsync(setupPage));

        Assert.NotEqual(oldLink, newLink);
        Assert.Contains("This link has expired", await TestUsers.CreateClient(_factory).GetStringAsync(oldLink));
        Assert.Contains("Set your password", await TestUsers.CreateClient(_factory).GetStringAsync(newLink));
    }

    [Fact]
    public async Task TamperedLink_IsRejected()
    {
        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", NewSurname());

        var html = await TestUsers.CreateClient(_factory).GetStringAsync(link + "xyz");

        Assert.Contains("This link has expired", html);
    }

    [Fact]
    public async Task DeactivatedAccount_LinkStopsWorking()
    {
        var (email, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", NewSurname());
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email);
            user!.IsActive = false;
            await users.UpdateAsync(user);
        }

        Assert.Contains("This link has expired", await TestUsers.CreateClient(_factory).GetStringAsync(link));
    }

    [Fact]
    public async Task WeakPassword_IsRejected_AndLinkStillWorks()
    {
        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(await AdminAsync(), "Clinician", NewSurname());
        var staff = TestUsers.CreateClient(_factory);

        var response = await StaffFlow.SetPasswordAsync(staff, link, "short1A");

        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("short1A", html);
        Assert.Contains("data-valmsg-for=\"Input.Password\"", html);
        Assert.Contains("Set your password", await staff.GetStringAsync(link));
    }

    [Fact]
    public async Task LinkCannotBeMadeForAPatient()
    {
        var patientEmail = await TestUsers.CreateAsync(_factory, "Patient");
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var service = scope.ServiceProvider.GetRequiredService<StaffAccountService>();
        var patient = await users.FindByEmailAsync(patientEmail);
        patient!.MustChangePassword = true;
        await users.UpdateAsync(patient);

        Assert.Null(await service.CreateSetPasswordTokenAsync(patient.Id, actorUserId: "someone-else"));
    }
}
