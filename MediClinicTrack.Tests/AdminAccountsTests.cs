using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Admin dashboard tiles drill through to /Admin/Accounts?show=... (Admin only).
// Each test makes its own database so the numbers are exact. All data is synthetic.
public class AdminAccountsTests
{
    private const string PatientIdNumber = "TESTID424242";

    // Known accounts:
    //   Admin (signed in)                          active staff
    //   Clinician, has set password                active staff
    //   Receptionist, deactivated                  deactivated
    //   Manager made through Create staff          active staff, yet to set password
    //   Patient with a record                      active patient
    //   Patient, deactivated                       deactivated
    private static async Task<(TestAppFactory Factory, HttpClient Admin, string ClinicianEmail, string NewStaffEmail, string PatientEmail)> SetUpAsync()
    {
        var factory = new TestAppFactory();
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager", "Patient" })
            await TestUsers.EnsureRoleAsync(factory, role);

        var admin = await TestUsers.SignedInClientAsync(factory, "Admin");
        var clinician = await TestUsers.CreateAsync(factory, "Clinician");
        await TestUsers.CreateAsync(factory, "Receptionist", isActive: false);
        var (newStaff, _, _) = await StaffFlow.CreateWithLinkAsync(admin, "Manager", "Drillthrough");
        var patient = await TestUsers.CreatePatientAsync(factory, "Test Patient Drill", PatientIdNumber);
        var oldPatient = await TestUsers.CreateAsync(factory, "Patient");
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(oldPatient))!;
            user.IsActive = false;
            await users.UpdateAsync(user);
        }
        return (factory, admin, clinician, newStaff, patient);
    }

    private static int RowCount(string html) => Regex.Matches(html, "data-account-id=\"").Count;

    private static int TileNumber(string dashboard, string id)
    {
        var match = Regex.Match(dashboard, $"id=\"{id}\">(\\d+)<");
        Assert.True(match.Success, $"No tile {id}");
        return int.Parse(match.Groups[1].Value);
    }

    // ---------- Who can open the page ----------

    [Theory]
    [InlineData("All")]
    [InlineData("ActiveStaff")]
    [InlineData("WaitingToSetPassword")]
    [InlineData("Deactivated")]
    public async Task Admin_CanOpenEachList(string show)
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var response = await admin.GetAsync($"/Admin/Accounts?show={show}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_AreRefused(string role)
    {
        using var factory = new TestAppFactory();
        var client = await TestUsers.SignedInClientAsync(factory, role);

        var response = await client.GetAsync("/Admin/Accounts?show=All");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        using var factory = new TestAppFactory();

        var response = await TestUsers.CreateClient(factory).GetAsync("/Admin/Accounts?show=All");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---------- Tiles ----------

    [Fact]
    public async Task EachTile_IsALinkToItsList()
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin");

        Assert.Contains("href=\"/Admin/Accounts?show=All\" data-tile=\"stat-total\"", html);
        Assert.Contains("href=\"/Admin/Accounts?show=ActiveStaff\" data-tile=\"stat-active-staff\"", html);
        Assert.Contains("href=\"/Admin/Accounts?show=WaitingToSetPassword\" data-tile=\"stat-waiting\"", html);
        Assert.Contains("href=\"/Admin/Accounts?show=Deactivated\" data-tile=\"stat-deactivated\"", html);
    }

    [Theory]
    [InlineData("stat-total", "All", 6)]
    [InlineData("stat-active-staff", "ActiveStaff", 3)]
    [InlineData("stat-waiting", "WaitingToSetPassword", 1)]
    [InlineData("stat-deactivated", "Deactivated", 2)]
    public async Task TileNumber_MatchesTheRowsOnItsList(string tile, string show, int expected)
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var dashboard = await admin.GetStringAsync("/Admin");
        var list = await admin.GetStringAsync($"/Admin/Accounts?show={show}");

        Assert.Equal(expected, TileNumber(dashboard, tile));
        Assert.Equal(expected, RowCount(list));
    }

    // ---------- What each list holds ----------

    [Fact]
    public async Task ActiveStaff_LeavesOutPatientsAndDeactivated()
    {
        var (factory, admin, clinician, _, patient) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=ActiveStaff");

        Assert.Contains(clinician, html);
        Assert.DoesNotContain(patient, html);
        Assert.DoesNotContain("status-off", html);
    }

    [Fact]
    public async Task WaitingList_ShowsNewStaff_WithPasswordLinkButton()
    {
        var (factory, admin, clinician, newStaff, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=WaitingToSetPassword");

        Assert.Contains(newStaff, html);
        Assert.DoesNotContain(clinician, html);
        Assert.Contains("Password link<span class=\"visually-hidden\"> for " + newStaff, html);
    }

    [Fact]
    public async Task Deactivated_ShowsStaffAndPatients_WithReactivateForStaffOnly()
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=Deactivated");

        Assert.Single(Regex.Matches(html, ">\\s*Reactivate<span"));           // the receptionist
        Assert.Contains("Managed by reception", html);                         // the patient
    }

    [Fact]
    public async Task PatientRows_HaveNoButtons_AndNoIdNumber()
    {
        var (factory, admin, _, _, patient) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=All");

        Assert.Contains(patient, html);
        Assert.DoesNotContain(PatientIdNumber, html);
        var row = Regex.Match(html, "<li class=\"row-item\"[^>]*>(?:(?!</li>).)*" + Regex.Escape(patient) + "(?:(?!</li>).)*</li>", RegexOptions.Singleline);
        Assert.True(row.Success);
        Assert.DoesNotContain("<button", row.Value);
        Assert.DoesNotContain("EditDetails", row.Value);
    }

    [Fact]
    public async Task Tabs_MarkTheCurrentList()
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=Deactivated");

        Assert.Contains("<h1 class=\"h2 mb-1\">Deactivated <span class=\"text-nowrap\">(2)</span></h1>", html);
        Assert.Matches("class=\"account-tab active\"\\s+aria-current=\"page\"\\s+href=\"/Admin/Accounts\\?show=Deactivated\"", html);
    }

    [Fact]
    public async Task Tiles_HaveNoViewListText()
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin");

        Assert.DoesNotContain("View list", html);
    }

    // ---------- Back arrow on inner pages ----------

    private const string AdminBackButton =
        "<a class=\"back-button\" aria-label=\"Back to admin dashboard\" title=\"Back to admin dashboard\" data-back-button href=\"/Admin\">";

    [Theory]
    [InlineData("/Admin/Accounts?show=All")]
    [InlineData("/Admin/AuditLog")]
    [InlineData("/Admin/CreateStaff")]
    [InlineData("/Admin/Roles")]
    public async Task InnerAdminPages_HaveTheBackArrow_WithANameForScreenReaders(string page)
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync(page);

        Assert.Contains(AdminBackButton, html);
        Assert.DoesNotContain("&larr; Back to admin dashboard", html);
    }

    [Fact]
    public async Task StaffPages_HaveTheBackArrow()
    {
        var (factory, admin, clinician, _, _) = await SetUpAsync();
        using var _f = factory;
        using var scope = factory.Services.CreateScope();
        var id = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(clinician))!.Id;

        foreach (var page in new[] { $"/Admin/EditDetails/{id}", $"/Admin/ChangeRole/{id}", $"/Admin/SetupLink/{id}" })
            Assert.Contains(AdminBackButton, await admin.GetStringAsync(page));
    }

    [Fact]
    public async Task UnknownList_ShowsAllAccounts()
    {
        var (factory, admin, _, _, _) = await SetUpAsync();
        using var _f = factory;

        var html = await admin.GetStringAsync("/Admin/Accounts?show=Nonsense");

        Assert.Equal(6, RowCount(html));
    }
}
