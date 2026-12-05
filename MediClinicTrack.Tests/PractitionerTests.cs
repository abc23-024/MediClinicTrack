using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// US03 Task 3.2: /Practitioner (list, add, deactivate) and /Practitioner/Hours/{id}
// (one practitioner's working hours). All names below are synthetic.
public class PractitionerTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Practitioner";
    private readonly TestAppFactory _factory;

    public PractitionerTests(TestAppFactory factory) => _factory = factory;

    // ================= Who can open the pages =================

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task ManagerAndAdmin_CanOpenBothPages(string role)
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Page)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(HoursPage(practitionerId))).StatusCode);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_AreRefusedBothPages(string role)
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        foreach (var url in new[] { Page, HoursPage(practitionerId) })
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin_ForBothPages()
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = TestUsers.CreateClient(_factory);

        foreach (var url in new[] { Page, HoursPage(practitionerId) })
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
    }

    // ================= Who can use the forms (POSTs are protected too) =================

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task ManagerAndAdmin_CanUseEveryForm(string role)
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var name = UniqueName("Test Practitioner " + role);
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var create = await PostCreateAsync(client, name, "General practice", facilityId.ToString());
        var addHours = await PostAddHoursAsync(client, practitionerId, "Wednesday", "08:00", "12:00", "20");
        var deactivate = await PostDeactivateAsync(client, practitionerId);

        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, addHours.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, deactivate.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        Assert.Single(db.Practitioners, p => p.FullName == name);
        Assert.Single(db.WorkingHours, w => w.PractitionerId == practitionerId);
        Assert.False(db.Practitioners.Single(p => p.Id == practitionerId).IsActive);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_CannotUseAnyForm(string role)
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var name = UniqueName("Should Not Save");
        // A real token from a Manager's page, so only the role check can stop the request.
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await manager.GetStringAsync(Page));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var responses = new[]
        {
            await client.PostAsync(Page + "/Create", CreateForm(token, name, "", facilityId.ToString())),
            await client.PostAsync($"{Page}/AddHours/{practitionerId}", HoursForm(token, "Monday", "08:00", "12:00", "20")),
            await client.PostAsync($"{Page}/Deactivate/{practitionerId}", TokenOnly(token))
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
        AssertNothingChanged(name, practitionerId);
    }

    [Fact]
    public async Task SignedOutUser_CannotUseAnyForm_AndIsSentToLogin()
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var name = UniqueName("Should Not Save");
        var client = TestUsers.CreateClient(_factory);
        // The login page gives a signed-out visitor a valid anti-forgery token + cookie.
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        var responses = new[]
        {
            await client.PostAsync(Page + "/Create", CreateForm(token, name, "", facilityId.ToString())),
            await client.PostAsync($"{Page}/AddHours/{practitionerId}", HoursForm(token, "Monday", "08:00", "12:00", "20")),
            await client.PostAsync($"{Page}/Deactivate/{practitionerId}", TokenOnly(token))
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
        AssertNothingChanged(name, practitionerId);
    }

    // ================= Layout and menu =================

    [Fact]
    public async Task Page_UsesWorkspaceShell_AndManagerMenuHasPractitioners()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Page);

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Matches(new Regex("<a [^>]*class=\"app-nav-link active\"[^>]*href=\"/Practitioner\""), html);
    }

    // ================= Add practitioner =================

    [Fact]
    public async Task Create_SavesPractitioner_AndListShowsFacilityName()
    {
        var facilityName = UniqueName("Test Facility Listed");
        var facilityId = AddFacility(facilityName);
        var name = UniqueName("Test Practitioner Saved");
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostCreateAsync(client, name, "Paediatrics", facilityId.ToString());

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Page, response.Headers.Location!.OriginalString);
        using var scope = _factory.Services.CreateScope();
        var saved = Db(scope).Practitioners.Single(p => p.FullName == name);
        Assert.Equal("Paediatrics", saved.Specialty);
        Assert.Equal(facilityId, saved.FacilityId);
        Assert.True(saved.IsActive);
        var html = await client.GetStringAsync(Page);
        Assert.Contains(name, html);
        Assert.Contains(facilityName, html);
    }

    [Fact]
    public async Task Create_WithEmptyName_ShowsErrorNextToField_AndSavesNothing()
    {
        var facilityId = AddFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountPractitioners();

        var response = await PostCreateAsync(client, "", "Paediatrics", facilityId.ToString());

        await AssertFieldErrorAsync(response, "Form_FullName", "full name");
        Assert.Equal(before, CountPractitioners());
    }

    [Fact]
    public async Task Create_WithNoFacility_ShowsErrorNextToField_AndSavesNothing()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountPractitioners();

        var response = await PostCreateAsync(client, UniqueName("Test Practitioner NoFacility"), "", "");

        await AssertFieldErrorAsync(response, "Form_FacilityId", "Choose a facility");
        Assert.Equal(before, CountPractitioners());
    }

    [Fact]
    public async Task Create_WithInactiveFacility_IsRejected_AndSavesNothing()
    {
        var inactiveId = AddFacility(isActive: false);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountPractitioners();

        var response = await PostCreateAsync(client, UniqueName("Test Practitioner Inactive"), "", inactiveId.ToString());

        await AssertFieldErrorAsync(response, "Form_FacilityId", "active facility");
        Assert.Equal(before, CountPractitioners());
    }

    [Fact]
    public async Task Create_WithUnknownFacility_IsRejected_AndSavesNothing()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountPractitioners();

        var response = await PostCreateAsync(client, UniqueName("Test Practitioner Unknown"), "", "999999");

        await AssertFieldErrorAsync(response, "Form_FacilityId", "active facility");
        Assert.Equal(before, CountPractitioners());
    }

    [Fact]
    public async Task FacilityDropdown_ListsActiveFacilitiesOnly()
    {
        var activeName = UniqueName("Test Facility Open");
        var inactiveName = UniqueName("Test Facility Closed");
        AddFacility(activeName);
        AddFacility(inactiveName, isActive: false);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Page);

        Assert.Contains($">{activeName}</option>", html);
        Assert.DoesNotContain(inactiveName, html);
    }

    // ================= Deactivate =================

    [Fact]
    public async Task Deactivate_SetsIsActiveFalse_AndKeepsTheRow()
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountPractitioners();

        var response = await PostDeactivateAsync(client, practitionerId);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(before, CountPractitioners());
        using var scope = _factory.Services.CreateScope();
        Assert.False(Db(scope).Practitioners.Single(p => p.Id == practitionerId).IsActive);
    }

    [Fact]
    public async Task Deactivate_UnknownId_Returns404()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostDeactivateAsync(client, 999999);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ================= Working hours =================

    [Fact]
    public async Task Hours_UnknownPractitioner_Returns404_ForPageAndForm()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));

        var page = await client.GetAsync(HoursPage(999999));
        var post = await client.PostAsync($"{Page}/AddHours/999999", HoursForm(token, "Monday", "08:00", "12:00", "20"));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task AddHours_SavesRow_AndPageListsIt()
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostAddHoursAsync(client, practitionerId, "Monday", "08:00", "12:00", "20");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(HoursPage(practitionerId), response.Headers.Location!.OriginalString);
        using var scope = _factory.Services.CreateScope();
        var row = Db(scope).WorkingHours.Single(w => w.PractitionerId == practitionerId);
        Assert.Equal(DayOfWeek.Monday, row.DayOfWeek);
        Assert.Equal(new TimeSpan(8, 0, 0), row.StartTime);
        Assert.Equal(new TimeSpan(12, 0, 0), row.EndTime);
        Assert.Equal(20, row.SlotLengthMinutes);
        var html = await client.GetStringAsync(HoursPage(practitionerId));
        Assert.Contains("08:00", html);
        Assert.Contains("12:00", html);
    }

    // Each rule: the page comes back (200, not a redirect) with the error next to the right
    // field, and nothing is saved.
    [Theory]
    [InlineData("Monday", "10:00", "09:00", "20", "Form_EndTime", "after the start")]           // end before start
    [InlineData("Monday", "09:00", "09:00", "20", "Form_EndTime", "after the start")]           // end equals start
    [InlineData("Monday", "08:00", "12:00", "5", "Form_SlotLengthMinutes", "between 10 and 120")]   // slot too short
    [InlineData("Monday", "08:00", "12:00", "121", "Form_SlotLengthMinutes", "between 10 and 120")] // slot too long
    [InlineData("Monday", "09:00", "10:00", "25", "Form_SlotLengthMinutes", "fit evenly")]      // 60 min / 25 leaves a gap
    [InlineData("", "08:00", "12:00", "20", "Form_DayOfWeek", "Choose a day")]                  // no day
    [InlineData("Monday", "", "12:00", "20", "Form_StartTime", "start time")]                   // no start
    public async Task AddHours_BadInput_ShowsErrorNextToField_AndSavesNothing(
        string day, string start, string end, string slot, string fieldId, string expectedText)
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostAddHoursAsync(client, practitionerId, day, start, end, slot);

        await AssertFieldErrorAsync(response, fieldId, expectedText);
        Assert.Equal(0, CountHours(practitionerId));
    }

    [Theory]
    [InlineData("11:00", "13:00")]   // starts inside the existing row
    [InlineData("07:00", "09:00")]   // ends inside the existing row
    [InlineData("09:00", "10:00")]   // fully inside the existing row
    [InlineData("07:00", "13:00")]   // covers the existing row
    [InlineData("08:00", "12:00")]   // exactly the same
    public async Task AddHours_OverlappingSameDay_IsRejected_AndSavesNothing(string start, string end)
    {
        var practitionerId = AddPractitioner(AddFacility());
        AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await PostAddHoursAsync(client, practitionerId, "Monday", start, end, "20");

        await AssertFieldErrorAsync(response, "Form_StartTime", "overlap");
        Assert.Equal(1, CountHours(practitionerId));
    }

    [Fact]
    public async Task AddHours_BackToBackOrOtherDayOrOtherPractitioner_IsAllowed()
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var otherPractitionerId = AddPractitioner(facilityId);
        AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var backToBack = await PostAddHoursAsync(client, practitionerId, "Monday", "12:00", "16:00", "30");
        var otherDay = await PostAddHoursAsync(client, practitionerId, "Tuesday", "08:00", "12:00", "20");
        var otherPractitioner = await PostAddHoursAsync(client, otherPractitionerId, "Monday", "08:00", "12:00", "20");

        Assert.Equal(HttpStatusCode.Redirect, backToBack.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, otherDay.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, otherPractitioner.StatusCode);
        Assert.Equal(3, CountHours(practitionerId));
        Assert.Equal(1, CountHours(otherPractitionerId));
    }

    [Fact]
    public async Task AddHours_ForDeactivatedPractitioner_IsRejected_AndSavesNothing()
    {
        var practitionerId = AddPractitioner(AddFacility(), isActive: false);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        // The page hides the form for an inactive practitioner, so take a token from the list page.
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));

        var response = await client.PostAsync($"{Page}/AddHours/{practitionerId}",
            HoursForm(token, "Monday", "08:00", "12:00", "20"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("deactivated", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, CountHours(practitionerId));
    }

    // ================= Removing a working-hours row =================

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task ManagerAndAdmin_CanRemoveRow_ThroughConfirmPage(string role)
    {
        var practitionerId = AddPractitioner(AddFacility());
        var hoursId = AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        // The hours page links to the confirm page; the confirm page changes nothing yet.
        Assert.Contains($"href=\"{RemovePage(practitionerId, hoursId)}\"",
            (await client.GetStringAsync(HoursPage(practitionerId))).Replace("&amp;", "&"));
        var confirm = await client.GetAsync(RemovePage(practitionerId, hoursId));
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var confirmHtml = await confirm.Content.ReadAsStringAsync();
        Assert.Contains("Yes, remove", confirmHtml);
        Assert.True(HoursRowExists(hoursId));

        var response = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}",
            RemoveForm(TestUsers.AntiforgeryToken(confirmHtml), hoursId));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(HoursPage(practitionerId), response.Headers.Location!.OriginalString);
        Assert.False(HoursRowExists(hoursId));
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    public async Task OtherRoles_CannotOpenConfirmPage_OrRemoveRow(string role)
    {
        var practitionerId = AddPractitioner(AddFacility());
        var hoursId = AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await manager.GetStringAsync(Page));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var page = await client.GetAsync(RemovePage(practitionerId, hoursId));
        var post = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}", RemoveForm(token, hoursId));

        Assert.StartsWith("/Identity/Account/AccessDenied", page.Headers.Location!.PathAndQuery);
        Assert.StartsWith("/Identity/Account/AccessDenied", post.Headers.Location!.PathAndQuery);
        Assert.True(HoursRowExists(hoursId));
    }

    [Fact]
    public async Task SignedOutUser_CannotOpenConfirmPage_OrRemoveRow_AndIsSentToLogin()
    {
        var practitionerId = AddPractitioner(AddFacility());
        var hoursId = AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        var page = await client.GetAsync(RemovePage(practitionerId, hoursId));
        var post = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}", RemoveForm(token, hoursId));

        Assert.StartsWith("/Identity/Account/Login", page.Headers.Location!.PathAndQuery);
        Assert.StartsWith("/Identity/Account/Login", post.Headers.Location!.PathAndQuery);
        Assert.True(HoursRowExists(hoursId));
    }

    [Fact]
    public async Task Remove_DeletesOnlyThatRow()
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var otherPractitionerId = AddPractitioner(facilityId);
        var target = AddHoursRow(practitionerId, DayOfWeek.Monday, 8, 12);
        var sameDayKept = AddHoursRow(practitionerId, DayOfWeek.Monday, 13, 16);
        var otherDayKept = AddHoursRow(practitionerId, DayOfWeek.Tuesday, 8, 12);
        var otherPractitionerKept = AddHoursRow(otherPractitionerId, DayOfWeek.Monday, 8, 12);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(RemovePage(practitionerId, target)));

        var response = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}", RemoveForm(token, target));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.False(HoursRowExists(target));
        Assert.True(HoursRowExists(sameDayKept));
        Assert.True(HoursRowExists(otherDayKept));
        Assert.True(HoursRowExists(otherPractitionerKept));
        // The practitioner themself is untouched.
        using var scope = _factory.Services.CreateScope();
        Assert.True(Db(scope).Practitioners.Single(p => p.Id == practitionerId).IsActive);
    }

    // The row exists, but the URL names a different practitioner: 404, and nothing is removed.
    [Fact]
    public async Task Remove_RowOfDifferentPractitioner_Returns404_AndKeepsRow()
    {
        var facilityId = AddFacility();
        var practitionerId = AddPractitioner(facilityId);
        var ownerId = AddPractitioner(facilityId);
        var otherRow = AddHoursRow(ownerId, DayOfWeek.Monday, 8, 12);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));

        var page = await client.GetAsync(RemovePage(practitionerId, otherRow));
        var post = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}", RemoveForm(token, otherRow));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.True(HoursRowExists(otherRow));
    }

    [Fact]
    public async Task Remove_UnknownRow_Returns404()
    {
        var practitionerId = AddPractitioner(AddFacility());
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));

        var page = await client.GetAsync(RemovePage(practitionerId, 999999));
        var post = await client.PostAsync($"{Page}/RemoveHours/{practitionerId}", RemoveForm(token, 999999));

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    // ================= Helpers =================

    private static string HoursPage(int practitionerId) => $"{Page}/Hours/{practitionerId}";

    private static string UniqueName(string prefix) => prefix + " " + Guid.NewGuid().ToString("N")[..6];

    private static ApplicationDbContext Db(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    // The page is shown again (not redirected) and the error is in the span next to the field.
    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string fieldId, string expectedText)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Matches(new Regex($"id=\"{fieldId}-error\"[^>]*>[^<]*{Regex.Escape(expectedText)}", RegexOptions.IgnoreCase), html);
    }

    private async Task<HttpResponseMessage> PostCreateAsync(HttpClient client, string name, string specialty, string facilityId)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));
        return await client.PostAsync(Page + "/Create", CreateForm(token, name, specialty, facilityId));
    }

    private async Task<HttpResponseMessage> PostAddHoursAsync(HttpClient client, int practitionerId,
        string day, string start, string end, string slot)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(HoursPage(practitionerId)));
        return await client.PostAsync($"{Page}/AddHours/{practitionerId}", HoursForm(token, day, start, end, slot));
    }

    private async Task<HttpResponseMessage> PostDeactivateAsync(HttpClient client, int practitionerId)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page));
        return await client.PostAsync($"{Page}/Deactivate/{practitionerId}", TokenOnly(token));
    }

    private static FormUrlEncodedContent TokenOnly(string token) =>
        new(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });

    private static FormUrlEncodedContent CreateForm(string token, string name, string specialty, string facilityId) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.FullName"] = name,
            ["Form.Specialty"] = specialty,
            ["Form.FacilityId"] = facilityId
        });

    private static FormUrlEncodedContent HoursForm(string token, string day, string start, string end, string slot) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.DayOfWeek"] = day,
            ["Form.StartTime"] = start,
            ["Form.EndTime"] = end,
            ["Form.SlotLengthMinutes"] = slot
        });

    private void AssertNothingChanged(string unsavedName, int practitionerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        Assert.DoesNotContain(db.Practitioners, p => p.FullName == unsavedName);
        Assert.Empty(db.WorkingHours.Where(w => w.PractitionerId == practitionerId));
        Assert.True(db.Practitioners.Single(p => p.Id == practitionerId).IsActive);
    }

    private int AddFacility(string? name = null, bool isActive = true)
    {
        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        var facility = new Facility { Name = name ?? UniqueName("Test Facility"), Location = "Test Location", IsActive = isActive };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }

    private int AddPractitioner(int facilityId, bool isActive = true)
    {
        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        var practitioner = new Practitioner
        {
            FullName = UniqueName("Test Practitioner"),
            Specialty = "General practice",
            FacilityId = facilityId,
            IsActive = isActive
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        return practitioner.Id;
    }

    private int AddHoursRow(int practitionerId, DayOfWeek day, int startHour, int endHour)
    {
        using var scope = _factory.Services.CreateScope();
        var db = Db(scope);
        var row = new WorkingHours
        {
            PractitionerId = practitionerId,
            DayOfWeek = day,
            StartTime = TimeSpan.FromHours(startHour),
            EndTime = TimeSpan.FromHours(endHour),
            SlotLengthMinutes = 20
        };
        db.WorkingHours.Add(row);
        db.SaveChanges();
        return row.Id;
    }

    private static string RemovePage(int practitionerId, int hoursId) =>
        $"{Page}/RemoveHours/{practitionerId}?hoursId={hoursId}";

    private static FormUrlEncodedContent RemoveForm(string token, int hoursId) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["hoursId"] = hoursId.ToString()
        });

    private bool HoursRowExists(int hoursId)
    {
        using var scope = _factory.Services.CreateScope();
        return Db(scope).WorkingHours.Any(w => w.Id == hoursId);
    }

    private int CountPractitioners()
    {
        using var scope = _factory.Services.CreateScope();
        return Db(scope).Practitioners.Count();
    }

    private int CountHours(int practitionerId)
    {
        using var scope = _factory.Services.CreateScope();
        return Db(scope).WorkingHours.Count(w => w.PractitionerId == practitionerId);
    }
}
