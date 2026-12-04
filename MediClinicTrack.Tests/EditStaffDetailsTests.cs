using System.Net;
using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Admin's Edit details page: /Admin/EditDetails/{id} (title, first name, surname of staff).
public class EditStaffDetailsTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public EditStaffDetailsTests(TestAppFactory factory) => _factory = factory;

    private async Task<HttpClient> AdminAsync()
    {
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(_factory, role);
        return await TestUsers.SignedInClientAsync(_factory, "Admin");
    }

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    private async Task<IList<Claim>> ClaimsOfAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetClaimsAsync((await users.FindByEmailAsync(email))!);
    }

    // A staff member created through the real Create staff form, so they have name claims.
    private async Task<(HttpClient Admin, string Email, string Id)> StaffWithNameAsync(string surname)
    {
        var admin = await AdminAsync();
        var (email, _, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", surname);
        return (admin, email, (await FindAsync(email)).Id);
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient admin, string id, string? title, string first, string surname) =>
        StaffFlow.PostFormAsync(admin, $"/Admin/EditDetails/{id}", new Dictionary<string, string>
        {
            ["Title"] = title ?? "",
            ["FirstName"] = first,
            ["Surname"] = surname
        });

    // ---------- Who can open the page ----------

    [Fact]
    public async Task Admin_CanOpenPage_WithCurrentNameFilledIn()
    {
        var (admin, email, id) = await StaffWithNameAsync("Openpage");

        var response = await admin.GetAsync($"/Admin/EditDetails/{id}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<label class=\"form-label\" for=\"FirstName\">First name</label>", html);
        Assert.Contains("value=\"Openpage\"", html);
        Assert.Contains(email, html);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync($"/Admin/EditDetails/{(await FindAsync(target)).Id}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");

        var response = await TestUsers.CreateClient(_factory).GetAsync($"/Admin/EditDetails/{(await FindAsync(target)).Id}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task OtherRole_CannotPostAChange()
    {
        var (_, email, id) = await StaffWithNameAsync("Nopost");
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await manager.PostAsync($"/Admin/EditDetails/{id}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["FirstName"] = "Hacked", ["Surname"] = "Hacked" }));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nopost", (await ClaimsOfAsync(email)).First(c => c.Type == ClaimTypes.Surname).Value);
    }

    [Fact]
    public async Task PatientAccount_IsNotEditableHere()
    {
        var patient = await TestUsers.CreateAsync(_factory, "Patient");
        var id = (await FindAsync(patient)).Id;
        var admin = await AdminAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/Admin/EditDetails/{id}")).StatusCode);

        // The save rule refuses too, not just the page.
        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<StaffAccountService>();
        var (result, _) = await service.UpdateDetailsAsync(id,
            new MediClinicTrack.Models.EditStaffDetailsViewModel { FirstName = "New", Surname = "Name" }, actorUserId: "someone-else");
        Assert.False(result.Succeeded);
        Assert.DoesNotContain(await ClaimsOfAsync(patient), c => c.Type == ClaimTypes.Surname && c.Value == "Name");
    }

    // ---------- Saving ----------

    [Fact]
    public async Task Saving_ChangesTheName_ButNotTheEmail()
    {
        var (admin, email, id) = await StaffWithNameAsync("Oldname");

        var response = await SaveAsync(admin, id, "Dr", "Kagiso", "Newname");

        Assert.Equal("/Admin", response.Headers.Location!.OriginalString);
        var claims = await ClaimsOfAsync(email);
        Assert.Equal("Newname", claims.Single(c => c.Type == ClaimTypes.Surname).Value);
        Assert.Equal("Kagiso", claims.Single(c => c.Type == ClaimTypes.GivenName).Value);
        Assert.Equal("Dr", claims.Single(c => c.Type == StaffNames.TitleClaim).Value);

        var user = await FindAsync(email);
        Assert.Equal(email, user.Email);
        Assert.Equal(email, user.UserName);

        var dashboard = await admin.GetStringAsync("/Admin");
        Assert.Contains("Dr Kagiso Newname", dashboard);
    }

    [Fact]
    public async Task ClearingTheTitle_RemovesIt()
    {
        var (admin, email, id) = await StaffWithNameAsync("Notitle");
        await SaveAsync(admin, id, "Dr", "Kagiso", "Notitle");

        await SaveAsync(admin, id, null, "Kagiso", "Notitle");

        Assert.DoesNotContain(await ClaimsOfAsync(email), c => c.Type == StaffNames.TitleClaim);
    }

    [Fact]
    public async Task NewName_ShowsOnTheirNextClick()
    {
        // The staff member sets their password through their link, then logs in.
        var admin = await AdminAsync();
        var (email, link, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Beforename");
        var staff = TestUsers.CreateClient(_factory);
        await StaffFlow.SetPasswordAsync(staff, link, TestUsers.Password);
        await TestUsers.LogInAsync(staff, email, TestUsers.Password);
        Assert.Contains("Beforename", await staff.GetStringAsync("/Clinician"));

        await SaveAsync(admin, (await FindAsync(email)).Id, null, "Kagiso", "Aftername");

        var page = await staff.GetStringAsync("/Clinician");
        Assert.Contains("Aftername", page);
        Assert.DoesNotContain("Beforename", page);
    }

    [Theory]
    [InlineData("", "Surname", "FirstName", "Enter the first name.")]
    [InlineData("Kagiso", "", "Surname", "Enter the surname.")]
    [InlineData("K4giso", "Surname", "FirstName", "Use letters, spaces, hyphens or apostrophes only.")]
    public async Task BadName_ShowsErrorNextToField_AndSavesNothing(string first, string surname, string field, string message)
    {
        var (admin, email, id) = await StaffWithNameAsync("Badinput");

        var response = await SaveAsync(admin, id, null, first, surname);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"id=\"{field}-error\"", html);
        Assert.Contains(message, html);
        Assert.Contains(email, html);
        Assert.Equal("Badinput", (await ClaimsOfAsync(email)).Single(c => c.Type == ClaimTypes.Surname).Value);
    }

    [Fact]
    public async Task MadeUpTitle_IsRefusedByTheServer()
    {
        var (admin, email, id) = await StaffWithNameAsync("Badtitle");

        var response = await SaveAsync(admin, id, "King", "Kagiso", "Badtitle");

        Assert.Contains("Choose a title from the list.", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(await ClaimsOfAsync(email), c => c.Type == StaffNames.TitleClaim);
    }

    [Fact]
    public async Task Dashboard_HasEditDetailsButton()
    {
        var (admin, _, id) = await StaffWithNameAsync("Button");

        var html = await admin.GetStringAsync("/Admin");

        Assert.Contains($"href=\"/Admin/EditDetails/{id}\"", html);
    }
}
