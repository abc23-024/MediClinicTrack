using System.Security.Claims;
using System.Text.RegularExpressions;
using MediClinicTrack.Services;

namespace MediClinicTrack.Tests;

// The staff workspace shell from the wireframes: role sidebar, top bar, header card.
public class WorkspaceLayoutTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public WorkspaceLayoutTests(TestAppFactory factory) => _factory = factory;

    [Theory]
    [InlineData("Admin", "/Admin")]
    [InlineData("Receptionist", "/Reception")]
    [InlineData("Clinician", "/Clinician")]
    [InlineData("Manager", "/Manager")]
    public async Task StaffDashboard_UsesWorkspaceShell(string role, string page)
    {
        var html = await (await TestUsers.SignedInClientAsync(_factory, role)).GetStringAsync(page);

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Contains("aria-label=\"Main navigation\"", html);
        Assert.DoesNotContain("Session timeout", html);   // label removed at Phenyo's request
        Assert.DoesNotContain("High contrast", html);   // removed at Phenyo's request
        Assert.Contains($"<span class=\"user-chip-role\">{role}</span>", html);
        // The Dashboard link for this role is marked as the current page.
        Assert.True(IsCurrentPage(html, page));
    }

    [Fact]
    public async Task Sidebar_ShowsOnlyThisRolesPages()
    {
        var admin = await (await TestUsers.SignedInClientAsync(_factory, "Admin")).GetStringAsync("/Admin");
        var reception = await (await TestUsers.SignedInClientAsync(_factory, "Receptionist")).GetStringAsync("/Reception");
        var clinician = await (await TestUsers.SignedInClientAsync(_factory, "Clinician")).GetStringAsync("/Clinician");

        Assert.True(HasNavLink(admin, "/Admin/CreateStaff"));
        Assert.True(HasNavLink(admin, "/Admin/Roles"));
        Assert.False(HasNavLink(admin, "/Reception/Register"));

        Assert.True(HasNavLink(reception, "/Reception/Register"));
        Assert.False(HasNavLink(reception, "/Admin/CreateStaff"));

        Assert.DoesNotContain("href=\"/Admin/", clinician);
        Assert.DoesNotContain("href=\"/Reception/Register\"", clinician);
    }

    [Fact]
    public async Task SubPage_UsesShell_AndMarksItsMenuItem()
    {
        var html = await (await TestUsers.SignedInClientAsync(_factory, "Admin")).GetStringAsync("/Admin/Roles");

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.True(IsCurrentPage(html, "/Admin/Roles"));
        Assert.False(IsCurrentPage(html, "/Admin"));
    }

    [Fact]
    public async Task ClinicianDashboard_HasNoNotBuiltPlaceholders_Left()
    {
        var html = await (await TestUsers.SignedInClientAsync(_factory, "Clinician")).GetStringAsync("/Clinician");

        // Task B2 replaced the Appointments placeholder with "My day"; task C2 replaced the
        // Follow-ups placeholder with the clinician's own follow-ups.
        Assert.DoesNotContain("Appointments: not part of this prototype yet", html);
        Assert.DoesNotContain("Follow-ups: not part of this prototype yet", html);
        Assert.Contains("id=\"my-followups\"", html);
    }

    [Fact]
    public async Task PrivacyPage_DoesNotUseTheStaffShell()
    {
        var html = await TestUsers.CreateClient(_factory).GetStringAsync("/Home/Privacy");

        Assert.DoesNotContain("id=\"app-sidebar\"", html);
    }

    [Theory]
    [InlineData("Dr Kagiso Micheals", "KM")]
    [InlineData("Lesedi Bow", "LB")]
    [InlineData("Ms Neo", "N")]
    [InlineData("admin@test.local", "A")]
    public void Initials_SkipTitles(string name, string expected)
    {
        Assert.Equal(expected, WorkspaceNav.Initials(name));
    }

    // Changed for US05 5.4: patients now use the workspace shell with their own menu
    // (it used to be empty). It holds only patient pages, never staff ones.
    [Fact]
    public void PatientsGetThePatientMenu_AndNoStaffPages()
    {
        var patient = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Patient") }, "test"));

        var menu = WorkspaceNav.For(patient).Select(i => $"{i.Controller}/{i.Action}").ToList();

        Assert.Equal(new[] { "Patient/Index", "AppointmentRequests/Create", "AppointmentRequests/Index" }, menu);
    }

    // A sidebar link (<a class="app-nav-link ..." href="...">), whatever order the attributes are in.
    private static bool HasNavLink(string html, string href) =>
        Regex.Matches(html, "<a [^>]*>").Any(m => m.Value.Contains("class=\"app-nav-link") && m.Value.Contains($"href=\"{href}\""));

    private static bool IsCurrentPage(string html, string href) =>
        Regex.Matches(html, "<a [^>]*>").Any(m => m.Value.Contains("class=\"app-nav-link active\"")
            && m.Value.Contains("aria-current=\"page\"") && m.Value.Contains($"href=\"{href}\""));
}
