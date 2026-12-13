using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Task B1 (page part): a Manager links a clinician account to a practitioner on /Practitioner.
// All names and accounts below are synthetic.
public class ClinicianLinkTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Practitioner";
    private readonly TestAppFactory _factory;

    public ClinicianLinkTests(TestAppFactory factory) => _factory = factory;

    // ================= Linking and unlinking =================

    [Fact]
    public async Task Link_SavesLink_PageShowsAccount_AndAuditsIt()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, clinicianEmail) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostLinkAsync(client, practitionerId, clinicianId);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(clinicianId, LinkedUserId(practitionerId));
        Assert.Contains(clinicianEmail, await client.GetStringAsync(Page));

        var audit = Assert.Single(AuditRows(clinicianId));
        Assert.Equal(AuditAction.ClinicianLinked, audit.Action);
        Assert.Equal(PractitionerName(practitionerId), audit.Summary);
        Assert.NotEqual(clinicianId, audit.ActorUserId);
    }

    [Fact]
    public async Task Unlink_ClearsLink_AndAuditsIt()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(client, practitionerId, clinicianId);

        var response = await PostLinkAsync(client, practitionerId, "");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Null(LinkedUserId(practitionerId));
        var rows = AuditRows(clinicianId);
        Assert.Equal(new[] { AuditAction.ClinicianLinked, AuditAction.ClinicianUnlinked }, rows.Select(r => r.Action));
        Assert.Equal(PractitionerName(practitionerId), rows[1].Summary);
    }

    [Fact]
    public async Task Link_ReplacingAnotherAccount_AuditsUnlinkAndLink()
    {
        var practitionerId = AddPractitioner();
        var (firstId, _) = await AddAccountAsync("Clinician");
        var (secondId, _) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(client, practitionerId, firstId);

        var response = await PostLinkAsync(client, practitionerId, secondId);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(secondId, LinkedUserId(practitionerId));
        Assert.Equal(AuditAction.ClinicianUnlinked, AuditRows(firstId).Last().Action);
        Assert.Equal(AuditAction.ClinicianLinked, Assert.Single(AuditRows(secondId)).Action);
    }

    [Fact]
    public async Task SecondLink_OfSameAccount_ToAnotherPractitioner_IsRefused()
    {
        var firstPractitioner = AddPractitioner();
        var secondPractitioner = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(client, firstPractitioner, clinicianId);

        var response = await PostLinkAsync(client, secondPractitioner, clinicianId);

        await AssertRowErrorAsync(response, secondPractitioner, "already linked to another practitioner");
        Assert.Equal(clinicianId, LinkedUserId(firstPractitioner));
        Assert.Null(LinkedUserId(secondPractitioner));
        Assert.Single(AuditRows(clinicianId)); // only the first link
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Manager")]
    [InlineData("Patient")]
    [InlineData("Admin")]
    public async Task Link_NonClinicianAccount_IsRefused(string role)
    {
        var practitionerId = AddPractitioner();
        var (userId, _) = await AddAccountAsync(role);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostLinkAsync(client, practitionerId, userId);

        await AssertRowErrorAsync(response, practitionerId, "Choose a clinician account");
        Assert.Null(LinkedUserId(practitionerId));
        Assert.Empty(AuditRows(userId));
    }

    [Fact]
    public async Task Link_InactiveClinician_IsRefused()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician", isActive: false);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostLinkAsync(client, practitionerId, clinicianId);

        await AssertRowErrorAsync(response, practitionerId, "deactivated");
        Assert.Null(LinkedUserId(practitionerId));
        Assert.Empty(AuditRows(clinicianId));
    }

    [Fact]
    public async Task Link_UnknownAccount_IsRefused()
    {
        var practitionerId = AddPractitioner();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostLinkAsync(client, practitionerId, Guid.NewGuid().ToString());

        await AssertRowErrorAsync(response, practitionerId, "Choose a clinician account");
        Assert.Null(LinkedUserId(practitionerId));
    }

    [Fact]
    public async Task Link_UnknownPractitioner_Returns404()
    {
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostLinkAsync(client, 999999, clinicianId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(AuditRows(clinicianId));
    }

    // ================= The dropdown =================

    [Fact]
    public async Task Dropdown_ListsOnlyActiveUnlinkedClinicians()
    {
        var linkedPractitioner = AddPractitioner();
        AddPractitioner(); // a row with an empty dropdown
        var (available, availableEmail) = await AddAccountAsync("Clinician");
        var (inactive, inactiveEmail) = await AddAccountAsync("Clinician", isActive: false);
        var (linked, linkedEmail) = await AddAccountAsync("Clinician");
        var (_, receptionistEmail) = await AddAccountAsync("Receptionist");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(client, linkedPractitioner, linked);

        var html = await client.GetStringAsync(Page);

        Assert.Contains($"<option value=\"{available}\">{availableEmail}</option>", html);
        Assert.DoesNotContain(inactiveEmail, html);
        Assert.DoesNotContain(receptionistEmail, html);
        // The linked account appears once only: as the current choice of its own row.
        Assert.Contains($"<option value=\"{linked}\" selected>{linkedEmail}</option>", html);
        Assert.DoesNotContain($"<option value=\"{linked}\">", html);
        Assert.DoesNotContain($"value=\"{inactive}\"", html);
    }

    [Fact]
    public async Task Page_ShowsNotLinked_AndLabelledDropdown_WithAntiForgery()
    {
        var practitionerId = AddPractitioner();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Page);

        Assert.Contains("Not linked", html);
        Assert.Matches(new Regex($"<label for=\"link-{practitionerId}\""), html);
        Assert.Matches(new Regex($"<select id=\"link-{practitionerId}\" name=\"clinicianUserId\""), html);
        // The link form carries its own anti-forgery token.
        Assert.Matches(new Regex(
            $"action=\"/Practitioner/LinkClinician/{practitionerId}\"[\\s\\S]*?name=\"__RequestVerificationToken\"[\\s\\S]*?</form>"), html);
    }

    [Fact]
    public async Task Admin_SeesLinkedAccount_ButNoLinkForm()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, clinicianEmail) = await AddAccountAsync("Clinician");
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(manager, practitionerId, clinicianId);
        var admin = await TestUsers.SignedInClientAsync(_factory, "Admin");

        var html = await admin.GetStringAsync(Page);

        Assert.Contains(clinicianEmail, html);
        Assert.DoesNotContain("/Practitioner/LinkClinician/", html);
    }

    // ================= Who can link =================

    [Theory]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_CannotLinkOrUnlink(string role)
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await PostLinkAsync(manager, practitionerId, clinicianId);
        var otherPractitioner = AddPractitioner();
        var (otherClinician, _) = await AddAccountAsync("Clinician");
        // A real token from the Manager's page, so only the role check can stop the request.
        var token = TestUsers.AntiforgeryToken(await manager.GetStringAsync(Page));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var responses = new[]
        {
            await client.PostAsync($"{Page}/LinkClinician/{otherPractitioner}", LinkForm(token, otherClinician)),
            await client.PostAsync($"{Page}/LinkClinician/{practitionerId}", LinkForm(token, ""))
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
        Assert.Null(LinkedUserId(otherPractitioner));
        Assert.Equal(clinicianId, LinkedUserId(practitionerId));
    }

    [Fact]
    public async Task SignedOutUser_CannotLink_AndIsSentToLogin()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        var response = await client.PostAsync($"{Page}/LinkClinician/{practitionerId}", LinkForm(token, clinicianId));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        Assert.Null(LinkedUserId(practitionerId));
    }

    [Fact]
    public async Task Link_WithoutAntiForgeryToken_IsRejected()
    {
        var practitionerId = AddPractitioner();
        var (clinicianId, _) = await AddAccountAsync("Clinician");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.PostAsync($"{Page}/LinkClinician/{practitionerId}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["clinicianUserId"] = clinicianId }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(LinkedUserId(practitionerId));
    }

    // ================= Helpers =================

    private static string UniqueName(string prefix) => prefix + " " + Guid.NewGuid().ToString("N")[..6];

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private int AddPractitioner() => WithDb(db =>
    {
        var facility = new Facility { Name = UniqueName("Test Facility"), Location = "Test Location", IsActive = true };
        db.Facilities.Add(facility);
        db.SaveChanges();
        var practitioner = new Practitioner
        {
            FullName = UniqueName("Test Practitioner"),
            Specialty = "General practice",
            FacilityId = facility.Id,
            IsActive = true
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        return practitioner.Id;
    });

    private async Task<(string Id, string Email)> AddAccountAsync(string role, bool isActive = true)
    {
        var email = await TestUsers.CreateAsync(_factory, role, isActive);
        return (WithDb(db => db.Users.Single(u => u.Email == email).Id), email);
    }

    private string? LinkedUserId(int practitionerId) =>
        WithDb(db => db.Practitioners.Single(p => p.Id == practitionerId).ApplicationUserId);

    private string PractitionerName(int practitionerId) =>
        WithDb(db => db.Practitioners.Single(p => p.Id == practitionerId).FullName);

    private List<AuditEntry> AuditRows(string targetUserId) =>
        WithDb(db => db.AuditEntries.Where(a => a.TargetUserId == targetUserId).OrderBy(a => a.Id).ToList());

    private static async Task<HttpResponseMessage> PostLinkAsync(HttpClient client, int practitionerId, string clinicianUserId)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));
        return await client.PostAsync($"{Page}/LinkClinician/{practitionerId}", LinkForm(token, clinicianUserId));
    }

    private static FormUrlEncodedContent LinkForm(string token, string clinicianUserId) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["clinicianUserId"] = clinicianUserId
        });

    // The page is shown again (not redirected) with the message next to that row's dropdown.
    private static async Task AssertRowErrorAsync(HttpResponseMessage response, int practitionerId, string expectedText)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Matches(new Regex($"id=\"link-{practitionerId}-error\"[^>]*>[^<]*{Regex.Escape(expectedText)}"), html);
        Assert.Contains($"aria-describedby=\"link-{practitionerId}-current link-{practitionerId}-error\"", html);
    }
}
