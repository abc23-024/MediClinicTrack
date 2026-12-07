using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// US02 (tasks 2.2, 2.3, 2.5): a patient requests an appointment, gets a tracking
// reference and sees "My requests". Feature originally by Munashe (PR #22, #23).
// All names, ID numbers and facilities below are synthetic.
public class AppointmentRequestTests : IClassFixture<TestAppFactory>
{
    private const string Form = "/AppointmentRequests/Create";
    private const string MyRequests = "/AppointmentRequests";
    private readonly TestAppFactory _factory;

    public AppointmentRequestTests(TestAppFactory factory) => _factory = factory;

    // Same "today" as the app: Botswana clinic time (UTC+2).
    private static DateOnly ClinicToday =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime);

    // ---- Who can open the pages ----

    [Theory]
    [InlineData(Form)]
    [InlineData(MyRequests)]
    public async Task Patient_CanOpenFormAndMyRequests(string page)
    {
        var (client, _) = await SignedInPatientAsync();

        var response = await client.GetAsync(page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Receptionist", Form)]
    [InlineData("Clinician", Form)]
    [InlineData("Manager", Form)]
    [InlineData("Admin", Form)]
    [InlineData("Receptionist", MyRequests)]
    [InlineData("Clinician", MyRequests)]
    [InlineData("Manager", MyRequests)]
    [InlineData("Admin", MyRequests)]
    [InlineData("Admin", "/AppointmentRequests/Submitted?reference=MCT-20260101-AAAAAA")]
    public async Task StaffRoles_AreRefused(string role, string page)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    // The POST is protected on the server too, not just the GET page.
    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task StaffRoles_CannotPostARequest(string role)
    {
        var facilityId = AddFacility();
        var (patient, _) = await SignedInPatientAsync();
        var token = TestUsers.AntiforgeryToken(await patient.GetStringAsync(Form));
        var client = await TestUsers.SignedInClientAsync(_factory, role);
        var reason = "Staff should not save " + Guid.NewGuid().ToString("N")[..6];

        var response = await client.PostAsync(Form, FormBody(token, facilityId, ClinicToday.AddDays(3), reason));

        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        Assert.Equal(0, CountRequests(r => r.Reason == reason));
    }

    [Theory]
    [InlineData(Form)]
    [InlineData(MyRequests)]
    [InlineData("/AppointmentRequests/Submitted?reference=MCT-20260101-AAAAAA")]
    public async Task SignedOutUser_IsSentToLogin(string page)
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---- A valid request ----

    [Fact]
    public async Task ValidRequest_IsSavedAsPending_WithATrackingReference()
    {
        var facilityId = AddFacility();
        var (client, email) = await SignedInPatientAsync();
        var date = ClinicToday.AddDays(7);

        var response = await PostFormAsync(client, facilityId, date, "  Synthetic check-up request  ");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        Assert.StartsWith("/AppointmentRequests/Submitted?reference=", location);

        var saved = RequestsOf(email).Single();
        Assert.Equal(AppointmentRequestStatuses.Pending, saved.Status);
        Assert.Matches(@"^MCT-\d{8}-[A-Z0-9]{6}$", saved.TrackingReference);
        Assert.Equal($"MCT-{ClinicToday:yyyyMMdd}", saved.TrackingReference[..12]);
        Assert.Equal(facilityId, saved.FacilityId);
        Assert.Equal(date, saved.TargetDate);
        Assert.Equal("Synthetic check-up request", saved.Reason);   // trimmed
        Assert.EndsWith(saved.TrackingReference, location);

        // The Submitted page shows the reference, and My requests lists it.
        var submitted = await client.GetAsync(location);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        Assert.Contains(saved.TrackingReference, await submitted.Content.ReadAsStringAsync());
        Assert.Contains(saved.TrackingReference, await client.GetStringAsync(MyRequests));
    }

    // 90 days ahead is the last allowed day.
    [Fact]
    public async Task DateExactly90DaysAhead_IsAccepted()
    {
        var facilityId = AddFacility();
        var (client, email) = await SignedInPatientAsync();

        var response = await PostFormAsync(client, facilityId, ClinicToday.AddDays(90), "Synthetic boundary request");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Single(RequestsOf(email));
    }

    // ---- Rejected requests: error next to the field, nothing saved ----

    [Fact]
    public async Task PastDate_IsRejected()
    {
        var facilityId = AddFacility();
        await AssertRejectedAsync(facilityId.ToString(), ClinicToday.AddDays(-1).ToString("yyyy-MM-dd"),
            "Synthetic reason", "TargetDate", "The date cannot be in the past.");
    }

    [Fact]
    public async Task DateMoreThan90DaysAhead_IsRejected()
    {
        var facilityId = AddFacility();
        await AssertRejectedAsync(facilityId.ToString(), ClinicToday.AddDays(91).ToString("yyyy-MM-dd"),
            "Synthetic reason", "TargetDate", "Please choose a date within the next 90 days.");
    }

    [Fact]
    public async Task NoFacility_IsRejected()
    {
        await AssertRejectedAsync("", ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            "Synthetic reason", "FacilityId", "Please choose a facility.");
    }

    [Fact]
    public async Task InactiveFacility_IsRejected()
    {
        var facilityId = AddFacility(isActive: false);
        await AssertRejectedAsync(facilityId.ToString(), ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            "Synthetic reason", "FacilityId", "Please choose a facility from the list.");
    }

    [Fact]
    public async Task UnknownFacilityId_IsRejected()
    {
        await AssertRejectedAsync("999999", ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            "Synthetic reason", "FacilityId", "Please choose a facility from the list.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    public async Task EmptyReason_IsRejected(string reason)
    {
        var facilityId = AddFacility();
        await AssertRejectedAsync(facilityId.ToString(), ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            reason, "Reason", "Please tell us the reason for your visit.");
    }

    [Fact]
    public async Task ReasonOver500Characters_IsRejected()
    {
        var facilityId = AddFacility();
        await AssertRejectedAsync(facilityId.ToString(), ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            new string('x', 501), "Reason", "The reason must be 500 characters or fewer.");
    }

    // Inactive facilities are not even offered in the list.
    [Fact]
    public async Task Form_ListsOnlyActiveFacilities()
    {
        var active = "Synthetic Active Clinic " + Guid.NewGuid().ToString("N")[..6];
        var inactive = "Synthetic Closed Clinic " + Guid.NewGuid().ToString("N")[..6];
        AddFacility(active);
        AddFacility(inactive, isActive: false);
        var (client, _) = await SignedInPatientAsync();

        var html = await client.GetStringAsync(Form);

        Assert.Contains(active, html);
        Assert.DoesNotContain(inactive, html);
    }

    // ---- Patients only see their own requests ----

    [Fact]
    public async Task PatientA_CannotSeePatientBsRequest()
    {
        var facilityId = AddFacility();
        var (clientA, _) = await SignedInPatientAsync();
        var (clientB, emailB) = await SignedInPatientAsync();
        await PostFormAsync(clientB, facilityId, ClinicToday.AddDays(5), "Synthetic request from B");
        var referenceB = RequestsOf(emailB).Single().TrackingReference;

        var submitted = await clientA.GetAsync("/AppointmentRequests/Submitted?reference=" + referenceB);
        var listA = await clientA.GetStringAsync(MyRequests);

        Assert.Equal(HttpStatusCode.NotFound, submitted.StatusCode);
        Assert.DoesNotContain(referenceB, listA);
        Assert.Contains("You have not made any requests yet.", listA);
        // B can still open their own.
        Assert.Equal(HttpStatusCode.OK,
            (await clientB.GetAsync("/AppointmentRequests/Submitted?reference=" + referenceB)).StatusCode);
    }

    [Fact]
    public async Task UnknownReference_Gives404()
    {
        var (client, _) = await SignedInPatientAsync();

        var response = await client.GetAsync("/AppointmentRequests/Submitted?reference=MCT-20260101-ZZZZZZ");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- Edge cases ----

    // A Patient-role account that has no Patient record linked to it.
    [Fact]
    public async Task AccountWithNoPatientRecord_GetsAClearError_AndNothingIsSaved()
    {
        var facilityId = AddFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Patient");
        var reason = "Synthetic orphan request " + Guid.NewGuid().ToString("N")[..6];

        var response = await PostFormAsync(client, facilityId, ClinicToday.AddDays(3), reason);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("We could not find a patient record for your account", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, CountRequests(r => r.Reason == reason));
    }

    [Fact]
    public async Task PostWithoutAntiforgeryToken_IsRejected()
    {
        var facilityId = AddFacility();
        var (client, email) = await SignedInPatientAsync();

        var response = await client.PostAsync(Form, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FacilityId"] = facilityId.ToString(),
            ["TargetDate"] = ClinicToday.AddDays(3).ToString("yyyy-MM-dd"),
            ["Reason"] = "Synthetic forged request"
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(RequestsOf(email));
    }

    // ---- Patient dashboard links ----

    // Was the holding page at /Dashboard; patients now land on /Patient (US05 5.4).
    [Fact]
    public async Task PatientDashboard_LinksToTheRequestPages()
    {
        var (client, _) = await SignedInPatientAsync();

        var html = await client.GetStringAsync("/Patient");

        Assert.Contains("href=\"/AppointmentRequests/Create\"", html);
        Assert.Contains("href=\"/AppointmentRequests\"", html);
    }

    // ---- Helpers ----

    private async Task AssertRejectedAsync(string facilityId, string date, string reason, string field, string message)
    {
        var (client, email) = await SignedInPatientAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Form));

        var response = await client.PostAsync(Form, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FacilityId"] = facilityId,
            ["TargetDate"] = date,
            ["Reason"] = reason,
            ["__RequestVerificationToken"] = token
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);   // form shown again, no redirect
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(message, FieldError(html, field));
        Assert.Empty(RequestsOf(email));
    }

    // The text of the error <span> that sits under the given field.
    private static string FieldError(string html, string field)
    {
        var match = Regex.Match(html,
            $"<span[^>]*data-valmsg-for=\"{field}\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
        Assert.True(match.Success, $"No error message element for {field}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
    }

    private async Task<(HttpClient Client, string Email)> SignedInPatientAsync()
    {
        var email = await TestUsers.CreatePatientAsync(_factory, "Synthetic Patient",
            "TEST" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant());
        var client = TestUsers.CreateClient(_factory);
        var login = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return (client, email);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, int facilityId, DateOnly date, string reason)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Form));
        return await client.PostAsync(Form, FormBody(token, facilityId, date, reason));
    }

    private static FormUrlEncodedContent FormBody(string token, int facilityId, DateOnly date, string reason) =>
        new(new Dictionary<string, string>
        {
            ["FacilityId"] = facilityId.ToString(),
            ["TargetDate"] = date.ToString("yyyy-MM-dd"),
            ["Reason"] = reason,
            ["__RequestVerificationToken"] = token
        });

    private int AddFacility(string? name = null, bool isActive = true)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var facility = new Facility
        {
            Name = name ?? "Synthetic Clinic " + Guid.NewGuid().ToString("N")[..6],
            Location = "Test Location",
            IsActive = isActive
        };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }

    private List<AppointmentRequest> RequestsOf(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AppointmentRequests.AsNoTracking()
            .Where(r => r.Patient.ApplicationUser.Email == email)
            .ToList();
    }

    private int CountRequests(System.Linq.Expressions.Expression<Func<AppointmentRequest, bool>> filter)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Reason is encrypted in the database (task 2.4), so a query like r.Reason == x can
        // never match. Load the rows (EF decrypts them) and filter in memory instead.
        return db.AppointmentRequests.AsNoTracking().AsEnumerable().Count(filter.Compile());
    }
}
