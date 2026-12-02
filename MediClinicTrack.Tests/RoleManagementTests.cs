using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// RBAC run by the Admin: /Admin/ChangeRole/{id} and /Admin/Roles.
public class RoleManagementTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public RoleManagementTests(TestAppFactory factory) => _factory = factory;

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    private async Task<IList<string>> RolesOfAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetRolesAsync((await users.FindByEmailAsync(email))!);
    }

    private async Task<HttpClient> AdminAsync()
    {
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(_factory, role);
        return await TestUsers.SignedInClientAsync(_factory, "Admin");
    }

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient admin, string userId, string newRole) =>
        StaffFlow.PostFormAsync(admin, $"/Admin/ChangeRole/{userId}", new Dictionary<string, string> { ["NewRole"] = newRole });

    // ---------- Who can open the pages ----------

    [Fact]
    public async Task Admin_CanOpenChangeRole_AndRolesPage()
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");
        var admin = await AdminAsync();

        var change = await admin.GetAsync($"/Admin/ChangeRole/{(await FindAsync(target)).Id}");
        var roles = await admin.GetAsync("/Admin/Roles");

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Contains("<label class=\"form-label\" for=\"NewRole\">New role</label>", await change.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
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

        foreach (var page in new[] { $"/Admin/ChangeRole/{(await FindAsync(target)).Id}", "/Admin/Roles" })
        {
            var response = await client.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var target = await TestUsers.CreateAsync(_factory, "Clinician");
        var client = TestUsers.CreateClient(_factory);

        foreach (var page in new[] { $"/Admin/ChangeRole/{(await FindAsync(target)).Id}", "/Admin/Roles" })
        {
            var response = await client.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
    }

    // ---------- Changing roles ----------

    [Fact]
    public async Task ChangingRole_AppliesOnTheirNextClick_WithoutLoggingOut()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        var staff = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(staff, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/Clinician")).StatusCode);

        var response = await ChangeAsync(await AdminAsync(), (await FindAsync(email)).Id, "Manager");

        Assert.Equal("/Admin", response.Headers.Location!.OriginalString);
        Assert.Equal(new[] { "Manager" }, await RolesOfAsync(email));

        // Same login session, new role:
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/Manager")).StatusCode);
        var old = await staff.GetAsync("/Clinician");
        Assert.StartsWith("/Identity/Account/AccessDenied", old.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Admin_CannotChangeOwnRole()
    {
        var adminEmail = await TestUsers.CreateAsync(_factory, "Admin");
        var admin = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(admin, adminEmail, TestUsers.Password);

        var response = await ChangeAsync(admin, (await FindAsync(adminEmail)).Id, "Receptionist");

        Assert.Contains("You cannot change your own role.", await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "Admin" }, await RolesOfAsync(adminEmail));
    }

    [Fact]
    public async Task PatientRole_CannotBeChosen()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        await TestUsers.EnsureRoleAsync(_factory, "Patient");

        var response = await ChangeAsync(await AdminAsync(), (await FindAsync(email)).Id, "Patient");

        Assert.Contains("Choose a staff role from the list.", await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "Receptionist" }, await RolesOfAsync(email));
    }

    [Fact]
    public async Task PatientAccount_CannotBeMadeStaff()
    {
        var patient = await TestUsers.CreateAsync(_factory, "Patient");

        var response = await (await AdminAsync()).GetAsync($"/Admin/ChangeRole/{(await FindAsync(patient)).Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task LastActiveAdmin_CannotBeMovedOutOfAdmin()
    {
        using var factory = new TestAppFactory();   // fresh database: only one Admin
        var email = await TestUsers.CreateAsync(factory, "Admin");
        await TestUsers.EnsureRoleAsync(factory, "Manager");
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var service = scope.ServiceProvider.GetRequiredService<StaffAccountService>();

        var result = await service.ChangeRoleAsync((await users.FindByEmailAsync(email))!.Id, "Manager", currentAdminId: "someone-else");

        Assert.False(result.Succeeded);
        Assert.Equal("You cannot move the last active Admin to another role.", result.Message);
    }

    [Fact]
    public async Task OtherRole_CannotPostAChange()
    {
        var target = await TestUsers.CreateAsync(_factory, "Receptionist");
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await manager.PostAsync($"/Admin/ChangeRole/{(await FindAsync(target)).Id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["NewRole"] = "Admin" }));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { "Receptionist" }, await RolesOfAsync(target));
    }

    // ---------- Roles and access table ----------

    [Fact]
    public void AccessTable_MatchesTheRealRoleChecks()
    {
        var rows = new AccessMatrixService().Build().Rows.ToDictionary(r => r.Path);

        Assert.Equal(new[] { "Admin" }, rows["/Admin"].AllowedRoles);
        Assert.Equal(new[] { "Receptionist" }, rows["/Reception"].AllowedRoles);
        Assert.Equal(new[] { "Clinician" }, rows["/Clinician"].AllowedRoles);
        Assert.Equal(new[] { "Manager" }, rows["/Manager"].AllowedRoles);
        Assert.Equal(AccessRule.AnySignedIn, rows["/Dashboard"].Rule);
        Assert.Equal(AccessRule.Everyone, rows["/Home"].Rule);
    }

    [Fact]
    public async Task RolesPage_ShowsTheTable()
    {
        var html = await (await AdminAsync()).GetStringAsync("/Admin/Roles");

        Assert.Contains("data-path=\"/Reception\"", html);
        Assert.Contains("Reception dashboard and patient registration", html);
    }
}
