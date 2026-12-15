using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Reception finds a patient (POST /Reception/Patients) and books them an appointment
// (/Reception/Patients/{id}/Request -> the existing Confirm page). All data is synthetic.
public class ReceptionBookForPatientTests : IClassFixture<TestAppFactory>
{
    private const string Search = "/Reception/Patients";
    private const string Reason = "Synthetic reason: phoned in with a sore ankle";
    private readonly TestAppFactory _factory;

    public ReceptionBookForPatientTests(TestAppFactory factory) => _factory = factory;

    private static DateOnly ClinicToday =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime);

    // Two weeks ahead, so every slot is in the future whenever the tests run.
    private static DateOnly Day => ClinicToday.AddDays(14);

    private static string BookPage(int patientId) => $"/Reception/Patients/{patientId}/Request";

    // ================= Search =================

    [Fact]
    public async Task Search_ByPartOfTheName_AnyCase_FindsThePatient()
    {
        var token = Suffix();
        var p = await AddPatientAsync($"Synthetic Kgosi{token} Testperson");
        var (client, _) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, $"kgosi{token.ToLowerInvariant()}");

        Assert.Contains(p.FullName, html);
        Assert.Contains($"href=\"{BookPage(p.PatientId)}\"", html);
        Assert.Contains(StaffDashboardService.MaskIdNumber(p.IdNumber), Results(html));   // masked, as on the dashboard
        Assert.DoesNotContain(p.IdNumber, html);                                          // full number nowhere on the page
        Assert.Contains("15 Jan 1990", html);       // date of birth
        Assert.Contains(">Active<", html);
    }

    [Fact]
    public async Task Search_ByExactIdNumber_FindsThePatient_ButPartOfItDoesNot()
    {
        var p = await AddPatientAsync("Synthetic Idsearch " + Suffix());
        var (client, _) = await SignedInReceptionistAsync();

        var exact = await SearchHtmlAsync(client, p.IdNumber);
        var part = await SearchHtmlAsync(client, p.IdNumber[..^2]);

        // The exact full number still finds the patient...
        Assert.Contains(p.FullName, Results(exact));
        Assert.Contains($"href=\"{BookPage(p.PatientId)}\"", Results(exact));
        // ...but the results show only the masked form. (The search box keeps what was typed.)
        Assert.Contains(StaffDashboardService.MaskIdNumber(p.IdNumber), Results(exact));
        Assert.DoesNotContain(p.IdNumber, Results(exact));
        Assert.DoesNotContain(p.FullName, part);
    }

    [Fact]
    public async Task Search_ByExactEmail_AnyCase_FindsThePatient()
    {
        var p = await AddPatientAsync("Synthetic Emailsearch " + Suffix());
        var (client, _) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, p.Email.ToUpperInvariant());

        Assert.Contains(p.FullName, html);
        Assert.Contains(StaffDashboardService.MaskIdNumber(p.IdNumber), Results(html));
        Assert.DoesNotContain(p.IdNumber, html);
    }

    [Fact]
    public async Task Search_ResultsNeverContainAFullIdNumber_OnlyTheLastFour()
    {
        var token = Suffix();
        var patients = new List<TestPatient>();
        for (var i = 0; i < 3; i++)
            patients.Add(await AddPatientAsync($"Synthetic Masked{token} {i}"));
        var (client, _) = await SignedInReceptionistAsync();

        var results = Results(await SearchHtmlAsync(client, $"Masked{token}"));

        foreach (var p in patients)
        {
            Assert.DoesNotContain(p.IdNumber, results);
            Assert.Contains($"<td class=\"text-nowrap\">{StaffDashboardService.MaskIdNumber(p.IdNumber)}</td>", results);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("S")]
    [InlineData("  S  ")]
    public async Task Search_UnderTwoCharacters_SearchesNothing_AndWritesNoAuditRow(string q)
    {
        await AddPatientAsync("Synthetic Shortquery " + Suffix());
        var (client, actorId) = await SignedInReceptionistAsync();

        var response = await PostSearchAsync(client, q);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<label for=\"patient-search\"", html);
        Assert.Contains("Type at least 2 characters", html);
        Assert.DoesNotContain("id=\"patient-results\"", html);
        Assert.DoesNotContain("id=\"results-count\"", html);
        Assert.Equal(0, SearchAuditCount(actorId));
    }

    [Fact]
    public async Task Search_ShowsAtMost20_AndSaysThereAreMore()
    {
        var token = Suffix();
        for (var i = 0; i < 25; i++)
            await AddPatientAsync($"Synthetic Many{token} {i:D2}");
        var (client, actorId) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, $"Many{token}");

        Assert.Equal(20, Regex.Matches(html, $"Synthetic Many{token} \\d\\d</th>").Count);
        Assert.Contains("Showing the first 20 matches", html);
        var audit = Assert.Single(SearchAudits(actorId));
        Assert.Equal("Searched patients (20 shown)", audit.Summary);
    }

    [Fact]
    public async Task Search_WritesOneAuditRow_WithTheCount_AndNotTheQuery()
    {
        var token = Suffix();
        await AddPatientAsync($"Synthetic Audit{token} One");
        await AddPatientAsync($"Synthetic Audit{token} Two");
        var (client, actorId) = await SignedInReceptionistAsync();

        await SearchHtmlAsync(client, $"Audit{token}");

        var audit = Assert.Single(SearchAudits(actorId));
        Assert.Equal("Searched patients (2 shown)", audit.Summary);
        Assert.DoesNotContain(token, audit.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Null(audit.TargetUserId);
        Assert.Equal("Patients searched", AuditService.Label(AuditAction.PatientSearched));
    }

    [Fact]
    public async Task Search_WithNoMatches_StillWritesOneRow_WithZero()
    {
        var (client, actorId) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, $"Nobody{Suffix()}");

        Assert.Contains("No patients match", html);
        Assert.Equal("Searched patients (0 shown)", Assert.Single(SearchAudits(actorId)).Summary);
    }

    [Fact]
    public async Task Search_DeactivatedPatient_IsShownAsDeactivated_WithNoBookLink()
    {
        var p = await AddPatientAsync("Synthetic Inactivesearch " + Suffix(), isActive: false);
        var (client, _) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, p.FullName);

        Assert.Contains(p.FullName, html);
        Assert.Contains(">Deactivated<", html);
        Assert.DoesNotContain($"href=\"{BookPage(p.PatientId)}\"", html);
    }

    [Fact]
    public async Task SearchPage_HasRegisterLink_AndNoInlineStyles()
    {
        var (client, _) = await SignedInReceptionistAsync();

        var html = await SearchHtmlAsync(client, "Synthetic");

        Assert.Contains("href=\"/Reception/Register\"", html);
        Assert.DoesNotContain("style=\"", BodyOf(html));
    }

    // ================= Search text never in a URL =================

    [Fact]
    public async Task Get_WithAQueryString_ShowsNoResults_AndWritesNoAuditRow()
    {
        var p = await AddPatientAsync("Synthetic Getquery " + Suffix());
        var (client, actorId) = await SignedInReceptionistAsync();

        // A real, exact ID number: a POST with it would find the patient.
        var response = await client.GetAsync($"{Search}?q={Uri.EscapeDataString(p.IdNumber)}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<label for=\"patient-search\"", html);
        Assert.DoesNotContain("id=\"results-count\"", html);
        Assert.DoesNotContain("id=\"patient-results\"", html);
        Assert.DoesNotContain(p.FullName, html);
        Assert.DoesNotContain(p.IdNumber, html);   // not even echoed back into the search box
        Assert.Equal(0, SearchAuditCount(actorId));
    }

    [Fact]
    public async Task SearchPost_WithoutAntiForgeryToken_IsRejected()
    {
        var p = await AddPatientAsync("Synthetic Searchnotoken " + Suffix());
        var (client, actorId) = await SignedInReceptionistAsync();

        var response = await client.PostAsync(Search, SearchForm(p.IdNumber));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(p.FullName, await response.Content.ReadAsStringAsync());
        Assert.Equal(0, SearchAuditCount(actorId));
    }

    [Fact]
    public async Task SearchForm_IsAPost_WithAToken()
    {
        var (client, _) = await SignedInReceptionistAsync();

        var html = await client.GetStringAsync(Search);

        var form = Regex.Match(html, "<form[^>]*role=\"search\"[^>]*>.*?</form>", RegexOptions.Singleline).Value;
        Assert.Contains("method=\"post\"", form);
        Assert.Contains("action=\"/Reception/Patients\"", form);
        Assert.Contains("name=\"__RequestVerificationToken\"", form);
    }

    [Fact]
    public async Task SearchText_IsInNoHrefOrActionUrl_OnTheResultsOrTheNextPages()
    {
        var token = Suffix();
        var p = await AddPatientAsync($"Synthetic Nourl{token} Testperson");
        var (client, _) = await SignedInReceptionistAsync();

        // By name, by exact ID number and by email: none may leak into any link or form target.
        foreach (var query in new[] { $"Nourl{token}", p.IdNumber, p.Email })
        {
            var response = await PostSearchAsync(client, query);
            var html = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(Search, response.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.Empty(response.RequestMessage.RequestUri.Query);   // no redirect to a ?q= URL
            Assert.Contains(p.FullName, Results(html));                // the search did run
            AssertNotInAnyUrl(html, query);

            // The page the row's link opens must not carry it either.
            var bookHref = Regex.Match(html, "href=\"(/Reception/Patients/\\d+/Request)\"").Groups[1].Value;
            Assert.Equal(BookPage(p.PatientId), bookHref);
            AssertNotInAnyUrl(await client.GetStringAsync(bookHref), query);
        }
    }

    // ================= Book for a patient =================

    [Fact]
    public async Task OpeningTheForm_WritesOneAuditRow_TargetingThePatient_IdsOnly()
    {
        var p = await AddPatientAsync("Synthetic Formview " + Suffix());
        var (client, actorId) = await SignedInReceptionistAsync();

        var response = await client.GetAsync(BookPage(p.PatientId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(FormViewAudits(actorId));
        Assert.Equal(p.UserId, audit.TargetUserId);
        Assert.Equal($"Patient {p.PatientId} request form opened", audit.Summary);
        Assert.DoesNotContain("Formview", audit.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(p.IdNumber, audit.Summary);
        Assert.DoesNotContain("1990", audit.Summary);   // date of birth
        Assert.Equal("Book-for-patient form viewed", AuditService.Label(AuditAction.BookForPatientViewed));
    }

    [Fact]
    public async Task OpeningTheForm_ForADeactivatedPatient_IsAlsoAudited()
    {
        var p = await AddPatientAsync("Synthetic Formviewinactive " + Suffix(), isActive: false);
        var (client, actorId) = await SignedInReceptionistAsync();

        await client.GetStringAsync(BookPage(p.PatientId));

        var audit = Assert.Single(FormViewAudits(actorId));
        Assert.Equal(p.UserId, audit.TargetUserId);
        Assert.Equal($"Patient {p.PatientId} request form opened", audit.Summary);
    }

    // The POST shows the form again (with the name and date of birth) when the input is invalid
    // or the patient is deactivated: that is audited too. The token comes from ANOTHER patient's
    // page, so the only view row for this patient is the one the POST writes.
    public static TheoryData<bool, int, string> RedisplayCases => new()
    {
        // isActive, daysFromToday, reason
        { true, -1, Reason },   // date in the past
        { true, 14, "" },       // no reason
        { false, 14, Reason }   // deactivated patient, valid input
    };

    [Theory]
    [MemberData(nameof(RedisplayCases))]
    public async Task PostThatShowsTheFormAgain_WritesOneViewRow_TargetingThePatient_IdsOnly(bool isActive, int daysFromToday, string reason)
    {
        var p = await AddPatientAsync("Synthetic Redisplay " + Suffix(), isActive);
        var tokenSource = await AddPatientAsync("Synthetic Redisplaytoken " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, actorId) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, tokenSource.PatientId);
        var dateOfBirth = WithDb(db => db.Patients.Single(x => x.Id == p.PatientId).DateOfBirth);

        var response = await client.PostAsync(BookPage(p.PatientId),
            Form(facilityId, ClinicToday.AddDays(daysFromToday), reason, token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Synthetic Redisplay", html);   // the form really was shown again
        Assert.Empty(RequestsOf(p.PatientId));
        var audit = Assert.Single(FormViewAudits(actorId), a => a.TargetUserId == p.UserId);
        Assert.Equal($"Patient {p.PatientId} request form opened", audit.Summary);
        Assert.DoesNotContain("Redisplay", audit.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(p.IdNumber, audit.Summary);
        Assert.DoesNotContain(p.Email, audit.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(dateOfBirth.Year.ToString(), audit.Summary);
    }

    [Fact]
    public async Task SuccessfulPost_WritesNoExtraViewRow()
    {
        var p = await AddPatientAsync("Synthetic Noredisplay " + Suffix());
        var tokenSource = await AddPatientAsync("Synthetic Noredisplaytoken " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, actorId) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, tokenSource.PatientId);

        var response = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason, token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.DoesNotContain(FormViewAudits(actorId), a => a.TargetUserId == p.UserId);
    }

    [Fact]
    public async Task OpeningTheForm_ForAnUnknownPatient_Gives404_AndWritesNoAuditRow()
    {
        var (client, actorId) = await SignedInReceptionistAsync();

        var response = await client.GetAsync(BookPage(999_999));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(FormViewAudits(actorId));
    }

    [Fact]
    public async Task BookPage_ShowsThePatient_AndTheSameFormFields()
    {
        var p = await AddPatientAsync("Synthetic Bookpage " + Suffix());
        var (client, _) = await SignedInReceptionistAsync();

        var response = await client.GetAsync(BookPage(p.PatientId));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(p.FullName, html);
        Assert.Contains("<label class=\"form-label\" for=\"Input_FacilityId\">Facility</label>", html);
        Assert.Contains("<label class=\"form-label\" for=\"Input_TargetDate\">Preferred date</label>", html);
        Assert.Contains("<label class=\"form-label\" for=\"Input_Reason\">Reason for visit</label>", html);
        Assert.Contains($"min=\"{ClinicToday:yyyy-MM-dd}\"", html);
        Assert.DoesNotContain(p.IdNumber, html);
        Assert.DoesNotContain("style=\"", BodyOf(html));
    }

    [Fact]
    public async Task BookPage_ListsOnlyActiveFacilities()
    {
        var p = await AddPatientAsync("Synthetic Facilitylist " + Suffix());
        var active = AddFacility(isActive: true);
        var inactive = AddFacility(isActive: false);
        var (client, _) = await SignedInReceptionistAsync();

        var html = await client.GetStringAsync(BookPage(p.PatientId));

        Assert.Contains($"<option value=\"{active}\">", html);
        Assert.DoesNotContain($"<option value=\"{inactive}\">", html);
    }

    [Fact]
    public async Task ValidForm_CreatesOnePendingRequest_AndGoesToConfirm_WithTheDatePreselected()
    {
        var p = await AddPatientAsync("Synthetic Validbook " + Suffix());
        var facilityId = AddFacility(isActive: true);
        AddPractitionerWithHours(facilityId);   // the Confirm page shows its date box only when someone works there
        var (client, _) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        var response = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, "  " + Reason + "  ", token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var saved = Assert.Single(RequestsOf(p.PatientId));
        Assert.Equal(AppointmentRequestStatuses.Pending, saved.Status);
        Assert.Matches(@"^MCT-\d{8}-[A-Z0-9]{6}$", saved.TrackingReference);
        Assert.Equal($"MCT-{ClinicToday:yyyyMMdd}", saved.TrackingReference[..12]);
        Assert.Equal(facilityId, saved.FacilityId);
        Assert.Equal(Day, saved.TargetDate);
        Assert.Equal(Reason, saved.Reason);   // trimmed, like the patient's own form

        var location = response.Headers.Location!.OriginalString;
        Assert.Equal($"/Reception/Triage/Confirm/{saved.Id}?date={Day:yyyy-MM-dd}", location);

        var confirm = await client.GetStringAsync(location);
        Assert.Contains($"Confirm request {saved.TrackingReference}", confirm);
        Assert.Contains($"value=\"{Day:yyyy-MM-dd}\"", confirm);

        // Leaving the Confirm page: the request waits in triage like any other.
        Assert.Contains($"Confirm/{saved.Id}\"", await client.GetStringAsync("/Reception/Triage"));
    }

    [Fact]
    public async Task Reason_IsStoredThroughTheSameEncryptingConverter_AsThePatientFlow()
    {
        var p = await AddPatientAsync("Synthetic Encrypted " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, _) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason, token));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = db.AppointmentRequests.AsNoTracking().Single(r => r.PatientId == p.PatientId);
        var converter = db.Model.FindEntityType(typeof(AppointmentRequest))!
            .FindProperty(nameof(AppointmentRequest.Reason))!.GetValueConverter();

        // The same entity property as every other request, so the same converter runs.
        var protectedConverter = Assert.IsType<ProtectedTextConverter>(converter);
        var stored = (string)protectedConverter.ConvertToProvider(saved.Reason)!;
        Assert.StartsWith(ProtectedTextConverter.Prefix, stored);
        Assert.DoesNotContain("sore ankle", stored);
        Assert.Equal(Reason, saved.Reason);   // and it reads back as plain text
    }

    [Fact]
    public async Task Audit_TargetsThePatient_WithTheReferenceOnly()
    {
        var p = await AddPatientAsync("Synthetic Auditbook " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, actorId) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason, token));

        var reference = Assert.Single(RequestsOf(p.PatientId)).TrackingReference;
        var audit = Assert.Single(WithDb(db => db.AuditEntries
            .Where(a => a.Action == AuditAction.RequestCreatedForPatient && a.ActorUserId == actorId).ToList()));
        Assert.Equal(p.UserId, audit.TargetUserId);
        Assert.Equal($"Created request {reference}", audit.Summary);
        Assert.DoesNotContain("sore ankle", audit.Summary);
        Assert.DoesNotContain("Auditbook", audit.Summary);
        Assert.Equal("Request created for patient", AuditService.Label(AuditAction.RequestCreatedForPatient));
    }

    public static TheoryData<int, string, string, string> InvalidForms => new()
    {
        // daysFromToday, reason, field, message
        { -1, Reason, "Input.TargetDate", "The date cannot be in the past." },
        { 91, Reason, "Input.TargetDate", "Please choose a date within the next 90 days." },
        { 14, "", "Input.Reason", "Please tell us the reason for your visit." },
        { 14, new string('x', 501), "Input.Reason", "The reason must be 500 characters or fewer." }
    };

    [Theory]
    [MemberData(nameof(InvalidForms))]
    public async Task InvalidDateOrReason_IsRefused_NextToTheField(int daysFromToday, string reason, string field, string message)
    {
        var p = await AddPatientAsync("Synthetic Invalid " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, actorId) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        var response = await client.PostAsync(BookPage(p.PatientId),
            Form(facilityId, ClinicToday.AddDays(daysFromToday), reason, token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(message, FieldError(html, field));
        Assert.Empty(RequestsOf(p.PatientId));
        Assert.Equal(0, BookAuditCount(actorId));
    }

    [Theory]
    [InlineData(false)]   // a deactivated facility
    [InlineData(true)]    // no such facility
    public async Task BadFacility_IsRefused_NextToTheField(bool unknown)
    {
        var p = await AddPatientAsync("Synthetic Badfacility " + Suffix());
        var facilityId = unknown ? 999_999 : AddFacility(isActive: false);
        var (client, _) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        var response = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason, token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Please choose a facility from the list.", FieldError(html, "Input.FacilityId"));
        Assert.Empty(RequestsOf(p.PatientId));
    }

    [Fact]
    public async Task UnknownPatient_Gives404_OnGetAndPost()
    {
        var facilityId = AddFacility(isActive: true);
        var p = await AddPatientAsync("Synthetic Tokenonly " + Suffix());
        var (client, _) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, p.PatientId);

        var get = await client.GetAsync(BookPage(999_999));
        var post = await client.PostAsync(BookPage(999_999), Form(facilityId, Day, Reason, token));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task DeactivatedPatient_IsRefused_WithAClearMessage()
    {
        var p = await AddPatientAsync("Synthetic Deactivated " + Suffix(), isActive: false);
        var other = await AddPatientAsync("Synthetic Tokensource " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, actorId) = await SignedInReceptionistAsync();
        var token = await TokenAsync(client, other.PatientId);

        var get = await client.GetStringAsync(BookPage(p.PatientId));
        var post = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason, token));
        var postHtml = await post.Content.ReadAsStringAsync();

        Assert.Contains("account is deactivated", get);
        Assert.DoesNotContain("name=\"Input.Reason\"", get);   // no form
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Contains("account is deactivated", postHtml);
        Assert.Empty(RequestsOf(p.PatientId));
        Assert.Equal(0, BookAuditCount(actorId));
    }

    [Fact]
    public async Task Service_RefusesDeactivatedPatient_EvenWhenCalledDirectly()
    {
        var p = await AddPatientAsync("Synthetic Directcall " + Suffix(), isActive: false);
        var facilityId = AddFacility(isActive: true);

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<AppointmentRequestService>();
        var result = await service.SubmitForPatientAsync(p.PatientId,
            new AppointmentRequestInput { FacilityId = facilityId, TargetDate = Day, Reason = Reason }, p.UserId);

        Assert.False(result.Succeeded);
        Assert.Empty(RequestsOf(p.PatientId));
    }

    // ================= End to end =================

    [Fact]
    public async Task EndToEnd_Search_Book_Confirm_PatientDashboardShowsTheAppointment()
    {
        var p = await AddPatientAsync("Synthetic Endtoend " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var practitioner = AddPractitionerWithHours(facilityId);
        var (client, _) = await SignedInReceptionistAsync();

        // 1. Search, and follow the row's "Book appointment" link.
        var results = await SearchHtmlAsync(client, p.FullName);
        var bookHref = Regex.Match(results, "href=\"(/Reception/Patients/\\d+/Request)\"").Groups[1].Value;
        Assert.Equal(BookPage(p.PatientId), bookHref);

        // 2. Book.
        var form = await client.GetStringAsync(bookHref);
        var booked = await client.PostAsync(bookHref, Form(facilityId, Day, Reason, TestUsers.AntiforgeryToken(form)));
        Assert.Equal(HttpStatusCode.Redirect, booked.StatusCode);
        var confirmUrl = booked.Headers.Location!.OriginalString;
        var request = Assert.Single(RequestsOf(p.PatientId));

        // 3. Confirm into a free slot on the existing Confirm page.
        var slotPage = await client.GetStringAsync($"{confirmUrl}&practitionerId={practitioner.Id}");
        var slot = Day.ToDateTime(new TimeOnly(9, 20)).ToString("yyyy-MM-ddTHH:mm");
        Assert.Contains($"value=\"{slot}\"", slotPage);
        var confirmed = await client.PostAsync($"/Reception/Triage/Confirm/{request.Id}", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["practitionerId"] = practitioner.Id.ToString(),
                ["startTime"] = slot,
                ["__RequestVerificationToken"] = TestUsers.AntiforgeryToken(slotPage)
            }));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Confirmed, Assert.Single(RequestsOf(p.PatientId)).Status);

        // 4. The patient sees it on their dashboard.
        var patient = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(patient, p.Email, TestUsers.Password)).StatusCode);
        var dashboard = await patient.GetStringAsync("/Patient");
        Assert.Contains(practitioner.Name, dashboard);
        Assert.Contains("09:20", dashboard);
        Assert.Contains(request.TrackingReference, dashboard);
    }

    // ================= After registering =================

    [Fact]
    public async Task PatientLinkPage_OffersBooking_ForAnActivePatient_Only()
    {
        var active = await AddPatientAsync("Synthetic Linkactive " + Suffix());
        var inactive = await AddPatientAsync("Synthetic Linkinactive " + Suffix(), isActive: false);
        var (client, _) = await SignedInReceptionistAsync();

        var activeHtml = await client.GetStringAsync($"/Reception/PatientLink/{active.UserId}");
        var inactiveHtml = await client.GetStringAsync($"/Reception/PatientLink/{inactive.UserId}");

        Assert.Contains($"href=\"{BookPage(active.PatientId)}\"", activeHtml);
        Assert.Contains("Book an appointment for this patient", activeHtml);
        Assert.DoesNotContain("Book an appointment for this patient", inactiveHtml);
    }

    [Fact]
    public async Task AfterRegistering_TheLinkPage_OffersBooking()
    {
        var (client, _) = await SignedInReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Reception/Register"));
        var email = $"registered-{Suffix().ToLowerInvariant()}@example.test";

        var response = await client.PostAsync("/Reception/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "Synthetic Newlyregistered " + Suffix(),
            ["IdType"] = "Passport",
            ["IdNumber"] = "REG" + Suffix(),
            ["DateOfBirth"] = "1985-03-02",
            ["Email"] = email,
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var html = await client.GetStringAsync(response.Headers.Location!.OriginalString);
        var patientId = WithDb(db => db.Patients.Single(x => x.ApplicationUser.Email == email).Id);
        Assert.Contains($"href=\"{BookPage(patientId)}\"", html);
    }

    // ================= Who can get in =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused_OnEveryPage(string role)
    {
        var p = await AddPatientAsync("Synthetic Rolecheck " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var search = await client.GetAsync(Search);
        var searchPost = await client.PostAsync(Search, SearchForm("Synthetic"));
        var get = await client.GetAsync(BookPage(p.PatientId));
        var post = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason));

        foreach (var response in new[] { search, searchPost, get, post })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
        Assert.Empty(RequestsOf(p.PatientId));
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin_OnEveryPage()
    {
        var p = await AddPatientAsync("Synthetic Signedout " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var client = TestUsers.CreateClient(_factory);

        var search = await client.GetAsync(Search);
        var searchPost = await client.PostAsync(Search, SearchForm("Synthetic"));
        var get = await client.GetAsync(BookPage(p.PatientId));
        var post = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason));

        foreach (var response in new[] { search, searchPost, get, post })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
        Assert.Empty(RequestsOf(p.PatientId));
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var p = await AddPatientAsync("Synthetic Noantiforgery " + Suffix());
        var facilityId = AddFacility(isActive: true);
        var (client, _) = await SignedInReceptionistAsync();

        var response = await client.PostAsync(BookPage(p.PatientId), Form(facilityId, Day, Reason));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(RequestsOf(p.PatientId));
    }

    // ================= Menu =================

    [Fact]
    public async Task FindPatient_IsInTheReceptionMenuAndDashboard_Only()
    {
        var (reception, _) = await SignedInReceptionistAsync();
        var receptionHtml = await reception.GetStringAsync("/Reception");

        Assert.True(HasNavLink(receptionHtml, Search));
        Assert.Contains("id=\"find-patient\"", receptionHtml);
        Assert.Matches(">\\s*Find patient\\s*<", receptionHtml);

        foreach (var (role, home) in new[] { ("Admin", "/Admin"), ("Manager", "/Manager"), ("Clinician", "/Clinician"), ("Patient", "/Patient") })
        {
            var client = role == "Patient"
                ? await SignedInPatientClientAsync()
                : await TestUsers.SignedInClientAsync(_factory, role);
            var html = await client.GetStringAsync(home);
            Assert.DoesNotContain($"href=\"{Search}\"", html);
            Assert.DoesNotContain("Find patient", html);
        }
    }

    [Fact]
    public async Task SearchPage_MarksFindPatientAsTheCurrentMenuItem()
    {
        var (client, _) = await SignedInReceptionistAsync();

        var html = await client.GetStringAsync(Search);

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Matches("<a [^>]*class=\"app-nav-link active\"[^>]*href=\"/Reception/Patients\"|<a [^>]*href=\"/Reception/Patients\"[^>]*class=\"app-nav-link active\"", html);
    }

    // ================= Helpers =================

    private sealed record TestPatient(int PatientId, string UserId, string Email, string FullName, string IdNumber);

    private async Task<TestPatient> AddPatientAsync(string fullName, bool isActive = true)
    {
        var idNumber = "TEST" + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, fullName, idNumber);
        return WithDb(db =>
        {
            var user = db.Users.Single(u => u.Email == email);
            user.IsActive = isActive;
            var patient = db.Patients.Single(p => p.ApplicationUserId == user.Id);
            return new TestPatient(patient.Id, user.Id, email, fullName, idNumber);
        });
    }

    private async Task<HttpClient> SignedInPatientClientAsync()
    {
        var p = await AddPatientAsync("Synthetic Menupatient " + Suffix());
        var client = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(client, p.Email, TestUsers.Password)).StatusCode);
        return client;
    }

    private async Task<(HttpClient Client, string UserId)> SignedInReceptionistAsync()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var client = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(client, email, TestUsers.Password)).StatusCode);
        return (client, WithDb(db => db.Users.Single(u => u.Email == email).Id));
    }

    private static async Task<string> TokenAsync(HttpClient client, int patientId) =>
        TestUsers.AntiforgeryToken(await client.GetStringAsync(BookPage(patientId)));

    // The search is a POST with the page's token, exactly as the browser sends it.
    private static async Task<HttpResponseMessage> PostSearchAsync(HttpClient client, string q)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Search));
        return await client.PostAsync(Search, SearchForm(q, token));
    }

    private static async Task<string> SearchHtmlAsync(HttpClient client, string q)
    {
        var response = await PostSearchAsync(client, q);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static FormUrlEncodedContent SearchForm(string q, string? token = null)
    {
        var fields = new Dictionary<string, string> { ["q"] = q };
        if (token is not null) fields["__RequestVerificationToken"] = token;
        return new FormUrlEncodedContent(fields);
    }

    // No href, action or formaction on the page holds the text, as typed or URL-encoded.
    private static void AssertNotInAnyUrl(string html, string text)
    {
        var urls = Regex.Matches(html, "\\b(?:href|action|formaction)=\"([^\"]*)\"", RegexOptions.IgnoreCase)
            .Select(m => WebUtility.UrlDecode(WebUtility.HtmlDecode(m.Groups[1].Value)))
            .ToList();
        Assert.NotEmpty(urls);
        foreach (var url in urls)
            Assert.DoesNotContain(text, url, StringComparison.OrdinalIgnoreCase);
    }

    private static FormUrlEncodedContent Form(int facilityId, DateOnly date, string reason, string? token = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["Input.FacilityId"] = facilityId.ToString(),
            ["Input.TargetDate"] = date.ToString("yyyy-MM-dd"),
            ["Input.Reason"] = reason
        };
        if (token is not null) fields["__RequestVerificationToken"] = token;
        return new FormUrlEncodedContent(fields);
    }

    // The results section only, HTML-decoded (so the mask's dots compare as text). The search box
    // above it keeps whatever was typed, which can be a full ID number.
    private static string Results(string html)
    {
        var match = Regex.Match(html, "<section class=\"dash-panel\" aria-labelledby=\"results-heading\">.*?</section>", RegexOptions.Singleline);
        Assert.True(match.Success, "No results section on the page.");
        return WebUtility.HtmlDecode(match.Value);
    }

    // The text of the validation message shown next to a field.
    private static string FieldError(string html, string field)
    {
        var match = Regex.Match(html, $"<span[^>]*data-valmsg-for=\"{Regex.Escape(field)}\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
        Assert.True(match.Success, $"No validation message element for {field}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
    }

    private static bool HasNavLink(string html, string href) =>
        Regex.Matches(html, "<a [^>]*>").Any(m => m.Value.Contains("class=\"app-nav-link") && m.Value.Contains($"href=\"{href}\""));

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string BodyOf(string html)
    {
        var start = html.IndexOf("<main", StringComparison.Ordinal);
        var end = html.IndexOf("</main>", StringComparison.Ordinal);
        return start >= 0 && end > start ? html[start..end] : html;
    }

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = work(db);
        db.SaveChanges();
        return result;
    }

    private List<AppointmentRequest> RequestsOf(int patientId) =>
        WithDb(db => db.AppointmentRequests.AsNoTracking().Where(r => r.PatientId == patientId).ToList());

    private List<AuditEntry> SearchAudits(string actorId) =>
        WithDb(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditAction.PatientSearched && a.ActorUserId == actorId).ToList());

    private int SearchAuditCount(string actorId) => SearchAudits(actorId).Count;

    private List<AuditEntry> FormViewAudits(string actorId) =>
        WithDb(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditAction.BookForPatientViewed && a.ActorUserId == actorId).ToList());

    private int BookAuditCount(string actorId) =>
        WithDb(db => db.AuditEntries.Count(a => a.Action == AuditAction.RequestCreatedForPatient && a.ActorUserId == actorId));

    private int AddFacility(bool isActive) => WithDb(db =>
    {
        var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location", IsActive = isActive };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    });

    // An active practitioner working 08:00-10:00 on Day, 20-minute slots.
    private (int Id, string Name) AddPractitionerWithHours(int facilityId) => WithDb(db =>
    {
        var practitioner = new Practitioner
        {
            FullName = "Synthetic Practitioner " + Suffix(),
            Specialty = "General",
            FacilityId = facilityId,
            IsActive = true
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitioner.Id,
            DayOfWeek = Day.DayOfWeek,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(10),
            SlotLengthMinutes = 20
        });
        return (practitioner.Id, practitioner.FullName);
    });
}
