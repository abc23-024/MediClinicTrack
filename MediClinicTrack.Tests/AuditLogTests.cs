using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Audit log: every Admin change to a staff account writes one AuditEntries row,
// shown on the Admin dashboard and on /Admin/AuditLog (Admin only).
public class AuditLogTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public AuditLogTests(TestAppFactory factory) => _factory = factory;

    // A signed-in Admin whose id we know, so we can check who the log says made the change.
    private async Task<(HttpClient Client, string Id)> AdminAsync()
    {
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(_factory, role);
        var email = await TestUsers.CreateAsync(_factory, "Admin");
        var client = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(client, email, TestUsers.Password);
        return (client, (await FindAsync(email)).Id);
    }

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    // The audit rows about one account, oldest first.
    private async Task<List<AuditEntry>> EntriesAboutAsync(string targetUserId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.AuditEntries.Where(a => a.TargetUserId == targetUserId)
            .OrderBy(a => a.Id).ToListAsync();
    }

    private static async Task<HttpResponseMessage> PostFromDashboardAsync(HttpClient admin, string action, string userId)
    {
        var token = TestUsers.AntiforgeryToken(await admin.GetStringAsync("/Admin"));
        return await admin.PostAsync($"/Admin/{action}/{userId}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
    }

    // ---------- Who can open the page ----------

    [Fact]
    public async Task Admin_CanOpenAuditLog()
    {
        var (admin, _) = await AdminAsync();

        var response = await admin.GetAsync("/Admin/AuditLog");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1 class=\"h2 mb-1\">Audit log</h1>", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync("/Admin/AuditLog");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/Admin/AuditLog");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---------- Every change is recorded ----------

    [Fact]
    public async Task CreatingStaff_RecordsCreation_AndTheLink_ButNeverTheLinkItself()
    {
        var (admin, adminId) = await AdminAsync();

        var (email, link, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Auditcreate");
        var entries = await EntriesAboutAsync((await FindAsync(email)).Id);

        Assert.Equal(new[] { AuditAction.AccountCreated, AuditAction.SetPasswordLinkMade }, entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(adminId, e.ActorUserId));
        Assert.Contains("Clinician", entries[0].Summary);
        Assert.Contains(email, entries[0].Summary);

        var code = link.Split("code=")[1];
        Assert.All(entries, e => Assert.DoesNotContain(code, e.Summary));
        Assert.All(entries, e => Assert.DoesNotContain("SetPassword?", e.Summary));
    }

    [Fact]
    public async Task EditingDetails_RecordsOldAndNewName()
    {
        var (admin, adminId) = await AdminAsync();
        var (email, _, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Auditold");
        var id = (await FindAsync(email)).Id;

        await StaffFlow.PostFormAsync(admin, $"/Admin/EditDetails/{id}", new Dictionary<string, string>
        {
            ["Title"] = "Dr", ["FirstName"] = "Kagiso", ["Surname"] = "Auditnew"
        });

        var last = (await EntriesAboutAsync(id)).Last();
        Assert.Equal(AuditAction.DetailsEdited, last.Action);
        Assert.Equal(adminId, last.ActorUserId);
        Assert.Contains("\"Kagiso Auditold\"", last.Summary);
        Assert.Contains("\"Dr Kagiso Auditnew\"", last.Summary);
    }

    [Fact]
    public async Task SavingDetailsWithNoChange_RecordsNothing()
    {
        var (admin, _) = await AdminAsync();
        var (email, _, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Auditsame");
        var id = (await FindAsync(email)).Id;
        var before = (await EntriesAboutAsync(id)).Count;

        await StaffFlow.PostFormAsync(admin, $"/Admin/EditDetails/{id}", new Dictionary<string, string>
        {
            ["Title"] = "", ["FirstName"] = "Kagiso", ["Surname"] = "Auditsame"
        });

        Assert.Equal(before, (await EntriesAboutAsync(id)).Count);
    }

    [Fact]
    public async Task ChangingRole_RecordsFromAndTo()
    {
        var (admin, adminId) = await AdminAsync();
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var id = (await FindAsync(email)).Id;

        await StaffFlow.PostFormAsync(admin, $"/Admin/ChangeRole/{id}", new Dictionary<string, string> { ["NewRole"] = "Manager" });

        var entry = Assert.Single(await EntriesAboutAsync(id));
        Assert.Equal(AuditAction.RoleChanged, entry.Action);
        Assert.Equal(adminId, entry.ActorUserId);
        Assert.Contains("Receptionist → Manager", entry.Summary);
    }

    [Fact]
    public async Task DeactivatingAndReactivating_AreBothRecorded()
    {
        var (admin, adminId) = await AdminAsync();
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        var id = (await FindAsync(email)).Id;

        await PostFromDashboardAsync(admin, "Deactivate", id);
        await PostFromDashboardAsync(admin, "Reactivate", id);

        var entries = await EntriesAboutAsync(id);
        Assert.Equal(new[] { AuditAction.Deactivated, AuditAction.Reactivated }, entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(adminId, e.ActorUserId));
    }

    [Fact]
    public async Task RefusedChange_RecordsNothing()
    {
        var (admin, adminId) = await AdminAsync();

        // An Admin may not deactivate themselves.
        await PostFromDashboardAsync(admin, "Deactivate", adminId);

        Assert.Empty(await EntriesAboutAsync(adminId));
    }

    // ---------- Shown in the UI ----------

    [Fact]
    public async Task Dashboard_AndAuditLogPage_ShowTheChange()
    {
        var (admin, _) = await AdminAsync();
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        await StaffFlow.PostFormAsync(admin, $"/Admin/ChangeRole/{(await FindAsync(email)).Id}",
            new Dictionary<string, string> { ["NewRole"] = "Clinician" });

        var dashboard = await admin.GetStringAsync("/Admin");
        var page = await admin.GetStringAsync("/Admin/AuditLog");

        foreach (var html in new[] { dashboard, page })
        {
            Assert.Contains("Role changed", html);
            Assert.Contains($"Role of {email}: Receptionist → Clinician.", System.Net.WebUtility.HtmlDecode(html));
        }
        Assert.Contains("href=\"/Admin/AuditLog\"", dashboard);
    }

    [Fact]
    public async Task NewSystem_ShowsEmptyMessage()
    {
        using var factory = new TestAppFactory();   // fresh database: nothing recorded yet
        var admin = await TestUsers.SignedInClientAsync(factory, "Admin");

        var html = await admin.GetStringAsync("/Admin");

        Assert.Contains("No account changes recorded yet.", html);
    }
}
