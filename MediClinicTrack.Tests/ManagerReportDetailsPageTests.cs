using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// D3: the lists behind the manager report tiles (/Manager/ReportDetails).
// Only Managers may see them, because they can show patient names.
// All names are synthetic.
public class ManagerReportDetailsPageTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Manager/ReportDetails";

    private readonly TestAppFactory _factory;

    public ManagerReportDetailsPageTests(TestAppFactory factory) => _factory = factory;

    private static string Url(int facilityId, string reportType,
        string from = "2026-12-01", string to = "2026-12-31") =>
        $"{Page}?facilityId={facilityId}&from={from}&to={to}&reportType={reportType}";

    [Theory]
    [InlineData(ManagerReportTypes.Appointments)]
    [InlineData(ManagerReportTypes.Attended)]
    [InlineData(ManagerReportTypes.DidNotAttend)]
    [InlineData(ManagerReportTypes.Cancelled)]
    [InlineData(ManagerReportTypes.NoShowRate)]
    [InlineData(ManagerReportTypes.PendingRequests)]
    [InlineData(ManagerReportTypes.OldestWait)]
    [InlineData(ManagerReportTypes.OpenFollowUps)]
    [InlineData(ManagerReportTypes.OverdueFollowUps)]
    public async Task Manager_GetsIn_ForEveryReportType_AndPageIsNotCached(string reportType)
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Url(facilityId, reportType));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Receptionist")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused_AndNothingIsAudited(string role)
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, role);
        var before = CountReportViewed();

        var response = await client.GetAsync(Url(facilityId, ManagerReportTypes.Attended));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin_AndNothingIsAudited()
    {
        var facilityId = SeedFacility();
        var client = TestUsers.CreateClient(_factory);
        var before = CountReportViewed();

        var response = await client.GetAsync(Url(facilityId, ManagerReportTypes.Attended));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task OpeningAList_WritesOneAuditEntry_WithNoPatientDetails()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();

        await client.GetAsync(Url(facilityId, ManagerReportTypes.Attended));

        Assert.Equal(before + 1, CountReportViewed());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var summary = db.AuditEntries
            .Where(a => a.Action == AuditAction.ManagerReportViewed)
            .OrderByDescending(a => a.Id)
            .Select(a => a.Summary)
            .First();
        Assert.Contains($"facility {facilityId}", summary);
        Assert.Contains(ManagerReportTypes.Attended, summary);
        Assert.DoesNotContain("Synthetic Patient", summary);
    }

    [Theory]
    [InlineData("&from=not-a-date")]
    [InlineData("&to=not-a-date")]
    public async Task BadDates_ShowTheFriendlyPage_AndWriteNoAuditEntry(string brokenPart)
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();
        var url = $"{Page}?facilityId={facilityId}&from=2026-12-01&to=2026-12-31&reportType=attended";
        url = brokenPart.StartsWith("&from")
            ? url.Replace("&from=2026-12-01", brokenPart)
            : url.Replace("&to=2026-12-31", brokenPart);

        var response = await client.GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("This list cannot be shown", html);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task ReversedRange_ShowsTheFriendlyPage_AndWritesNoAuditEntry()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();

        var response = await client.GetAsync(
            Url(facilityId, ManagerReportTypes.Attended, from: "2026-12-31", to: "2026-12-01"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("This list cannot be shown", html);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task MissingFacility_ShowsTheFriendlyPage()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync($"{Page}?from=2026-12-01&to=2026-12-31&reportType=attended");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("This list cannot be shown", html);
    }

    [Fact]
    public async Task UnknownReportTypeOrFacility_IsNotFound_AndWritesNoAuditEntry()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();

        var badType = await client.GetAsync(Url(facilityId, "not-a-report"));
        var badFacility = await client.GetAsync(Url(999999, ManagerReportTypes.Attended));

        Assert.Equal(HttpStatusCode.NotFound, badType.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, badFacility.StatusCode);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task DashboardTiles_LinkToTheirLists_KeepingTheFacilityAndDates()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(
            $"/Manager?facilityId={facilityId}&from=2026-12-01&to=2026-12-31");

        var cards = Regex.Match(html, @"<ul\b[^>]*aria-labelledby=""report-range""[^>]*>(.*?)</ul>", RegexOptions.Singleline);
        Assert.True(cards.Success);
        Assert.Equal(9, Regex.Matches(cards.Value, @"class=""stat-value report-value""").Count);
        foreach (var reportType in new[]
        {
            ManagerReportTypes.Appointments, ManagerReportTypes.Attended, ManagerReportTypes.DidNotAttend,
            ManagerReportTypes.Cancelled, ManagerReportTypes.NoShowRate, ManagerReportTypes.PendingRequests,
            ManagerReportTypes.OldestWait, ManagerReportTypes.OpenFollowUps, ManagerReportTypes.OverdueFollowUps
        })
        {
            Assert.Matches($"href=\"[^\"]*ReportDetails[^\"]*reportType={Regex.Escape(reportType)}", cards.Value);
        }
        Assert.DoesNotContain("View the list", cards.Value);
        Assert.Matches($"href=\"[^\"]*facilityId={facilityId}[^\"]*\"", html);
        Assert.Contains("from=2026-12-01", html);
        Assert.Contains("to=2026-12-31", html);
    }

    [Fact]
    public async Task Range366Days_IsAccepted_And367IsRefused_OnBothPages()
    {
        var facilityId = SeedFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        // 2025-12-31 to 2026-12-31 is 366 days counting both ends. One day earlier is 367.
        var listOk = await client.GetStringAsync(Url(facilityId, ManagerReportTypes.Attended, "2025-12-31", "2026-12-31"));
        var listTooLong = await client.GetStringAsync(Url(facilityId, ManagerReportTypes.Attended, "2025-12-30", "2026-12-31"));
        var dashboardTooLong = await client.GetStringAsync($"/Manager?facilityId={facilityId}&from=2025-12-30&to=2026-12-31");

        Assert.DoesNotContain("This list cannot be shown", listOk);
        Assert.Contains("This list cannot be shown", listTooLong);
        Assert.Contains("Choose a range of 366 days or fewer.", listTooLong);
        Assert.Contains("Choose a range of 366 days or fewer.", dashboardTooLong);
    }

    // One active facility with no appointments. Names are unique so other tests can't clash.
    private int SeedFacility()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var facility = new Facility
        {
            Name = "Synthetic Report Clinic " + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
            Location = "Test Location",
            IsActive = true
        };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }

    private int CountReportViewed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditAction.ManagerReportViewed);
    }
}
