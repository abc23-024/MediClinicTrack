using System.Net;
using MediClinicTrack.Services;

namespace MediClinicTrack.Tests;

// GET /Reception, /Clinician, /Manager: each opens only for its own role.
public class StaffDashboardTests : IClassFixture<TestAppFactory>
{
    private static readonly string[] AllRoles = { "Patient", "Receptionist", "Clinician", "Manager", "Admin" };

    // Which role may open which page.
    private static readonly Dictionary<string, string> PageRole = new()
    {
        ["/Reception"] = "Receptionist",
        ["/Clinician"] = "Clinician",
        ["/Manager"] = "Manager"
    };

    private readonly TestAppFactory _factory;

    public StaffDashboardTests(TestAppFactory factory) => _factory = factory;

    public static TheoryData<string> Pages => new() { "/Reception", "/Clinician", "/Manager" };

    // Every (page, role) pair where the role is NOT allowed in.
    public static TheoryData<string, string> RefusedPairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var (page, allowed) in PageRole)
            foreach (var role in AllRoles.Where(r => r != allowed))
                data.Add(page, role);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task RightRole_CanOpenPage(string page)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, PageRole[page]);

        var response = await client.GetAsync(page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(RefusedPairs))]
    public async Task OtherRoles_AreRefused(string page, string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task SignedOutUser_IsSentToLogin(string page)
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [InlineData("Receptionist", "/Reception")]
    [InlineData("Clinician", "/Clinician")]
    [InlineData("Manager", "/Manager")]
    public async Task AfterLogin_StaffAreForwardedToTheirDashboard(string role, string expected)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync("/Dashboard");

        Assert.Equal(expected, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Reception_ListsNewPatient_WithMaskedIdNumber()
    {
        await TestUsers.CreatePatientAsync(_factory, "Test Patient Reception", "TESTID998877");
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync("/Reception");

        Assert.Contains("Test Patient Reception", html);
        Assert.Contains("8877", html);
        Assert.DoesNotContain("TESTID998877", html);   // full ID number never shown
    }

    [Fact]
    public async Task Manager_SeesTotals_ButNoPatientDetails()
    {
        await TestUsers.CreatePatientAsync(_factory, "Test Patient Manager", "TESTID554433");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync("/Manager");

        Assert.Contains("New patients per month", html);
        Assert.DoesNotContain("Test Patient Manager", html);
        Assert.DoesNotContain("4433", html);
    }

    [Theory]
    [InlineData("AB12345678", "•••• 5678")]
    [InlineData("123", "••••")]
    public void MaskIdNumber_ShowsOnlyLastFour(string input, string expected)
    {
        Assert.Equal(expected, StaffDashboardService.MaskIdNumber(input));
    }
}
