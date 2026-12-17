using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// B4: the reports catalogue (/Manager/Reports). Manager only. All names are synthetic.
public class ManagerReportsCatalogueTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Manager/Reports";

    private readonly TestAppFactory _factory;

    public ManagerReportsCatalogueTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task Manager_GetsIn_AndPageIsNotCached()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Receptionist")]
    [InlineData("Admin")]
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

    [Fact]
    public async Task ListsOnlyReportsThatAreBuilt()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync($"{Page}?facilityId={facilityId}&from=2026-12-01&to=2026-12-31");

        foreach (var entry in ReportCatalogue.All)
        {
            var name = WebUtility.HtmlEncode(entry.Name);
            if (entry.IsBuilt) Assert.Contains(name, html);
            else Assert.DoesNotContain(name, html);
        }
    }

    // D-28 regression: IsBuilt must match reality. A built report must answer 200 (so it is
    // never hidden from the catalogue again) and an unbuilt one must answer 404 (so the
    // catalogue can never link to a page that does not exist).
    [Fact]
    public async Task EveryCatalogueEntry_IsBuiltExactlyWhenItsPageExists()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        foreach (var entry in ReportCatalogue.All)
        {
            var response = await client.GetAsync(
                $"{entry.Path}?facilityId={facilityId}&from=2026-12-01&to=2026-12-31");

            var expected = entry.IsBuilt ? HttpStatusCode.OK : HttpStatusCode.NotFound;
            Assert.True(expected == response.StatusCode,
                $"{entry.Key} ({entry.Path}): IsBuilt={entry.IsBuilt}, expected {(int)expected}, got {(int)response.StatusCode}.");
        }
    }

    [Fact]
    public async Task ReportLinks_CarryTheFacilityAndDates()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync($"{Page}?facilityId={facilityId}&from=2026-12-01&to=2026-12-31");

        Assert.Contains($"facilityId={facilityId}", html);
        Assert.Contains("from=2026-12-01", html);
        Assert.Contains("to=2026-12-31", html);
    }

    [Fact]
    public async Task TooLongRange_ShowsTheMessage_AndNoReportLinks()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync($"{Page}?facilityId={facilityId}&from=2020-01-01&to=2026-12-31");

        Assert.Contains("Choose a range of 366 days or fewer.", html);
        Assert.DoesNotContain("Open report", html);
    }

    private int SeedFacility()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var facility = new Facility
        {
            Name = "Synthetic Catalogue Clinic " + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
            Location = "Test Location",
            IsActive = true
        };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }
}