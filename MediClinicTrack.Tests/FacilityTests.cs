using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// US03: /Facility, where a Manager (or Admin) adds and deactivates facilities.
// All facility names below are synthetic.
public class FacilityTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Facility";
    private readonly TestAppFactory _factory;

    public FacilityTests(TestAppFactory factory) => _factory = factory;

    // ---- Who can open the page ----

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task ManagerAndAdmin_CanOpenPage(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // The POST actions are protected on the server too, not just the GET page.
    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_CannotCreateOrDeactivate(string role)
    {
        var id = AddFacility("Test Facility Refused " + Guid.NewGuid().ToString("N")[..6]);
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await manager.GetStringAsync(Page));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var create = await client.PostAsync(Page + "/Create", Form(token, "Should Not Save", "Nowhere"));
        var deactivate = await client.PostAsync($"{Page}/Deactivate/{id}", Form(token));

        Assert.StartsWith("/Identity/Account/AccessDenied", create.Headers.Location!.PathAndQuery);
        Assert.StartsWith("/Identity/Account/AccessDenied", deactivate.Headers.Location!.PathAndQuery);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.DoesNotContain(db.Facilities, f => f.Name == "Should Not Save");
        Assert.True(db.Facilities.Single(f => f.Id == id).IsActive);
    }

    // ---- Layout and menu ----

    [Fact]
    public async Task Page_UsesWorkspaceShell_AndManagerMenuHasFacilities()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Page);

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Matches(new Regex("<a [^>]*class=\"app-nav-link active\"[^>]*href=\"/Facility\""), html);
    }

    // ---- Create ----

    [Fact]
    public async Task Create_SavesFacility()
    {
        var name = "Test Facility " + Guid.NewGuid().ToString("N")[..6];
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostCreateAsync(client, name, "Test Location North");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Page, response.Headers.Location!.OriginalString);
        using var scope = _factory.Services.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Facilities.Single(f => f.Name == name);
        Assert.Equal("Test Location North", saved.Location);
        Assert.True(saved.IsActive);
        Assert.Contains(name, await client.GetStringAsync(Page));
    }

    [Fact]
    public async Task Create_WithEmptyName_ShowsError_AndSavesNothing()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountFacilities();

        var response = await PostCreateAsync(client, "", "Test Location Empty");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);   // page shown again, not redirected
        var html = await response.Content.ReadAsStringAsync();
        // The error sits in the span next to the Name field.
        Assert.Matches(new Regex("id=\"Form_Name-error\"[^>]*>[^<]*required", RegexOptions.IgnoreCase), html);
        Assert.Equal(before, CountFacilities());
    }

    // ---- Deactivate ----

    [Fact]
    public async Task Deactivate_SetsIsActiveFalse_AndDeletesNothing()
    {
        var id = AddFacility("Test Facility Deactivate " + Guid.NewGuid().ToString("N")[..6]);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));
        var before = CountFacilities();

        var response = await client.PostAsync($"{Page}/Deactivate/{id}", Form(token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(before, CountFacilities());
        using var scope = _factory.Services.CreateScope();
        var facility = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Facilities.Single(f => f.Id == id);
        Assert.False(facility.IsActive);
    }

    // ---- Helpers ----

    private async Task<HttpResponseMessage> PostCreateAsync(HttpClient client, string name, string location)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));
        return await client.PostAsync(Page + "/Create", Form(token, name, location));
    }

    private static FormUrlEncodedContent Form(string token, string? name = null, string? location = null)
    {
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
        if (name != null) form["Form.Name"] = name;
        if (location != null) form["Form.Location"] = location;
        return new FormUrlEncodedContent(form);
    }

    private int AddFacility(string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var facility = new Facility { Name = name, Location = "Test Location", IsActive = true };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }

    private int CountFacilities()
    {
        using var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Facilities.Count();
    }
}
