using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Task A1: a receptionist declines a pending request with a fixed reason, from the confirm
// page (POST /Reception/Triage/Decline/{id}). All names, references and reasons are synthetic.
public class DeclineTests : IClassFixture<TestAppFactory>
{
    private const string Reason = "Synthetic reason for visit: itchy rash on one arm, wants it checked";
    private const string ReasonWords = "itchy rash";
    private readonly TestAppFactory _factory;

    public DeclineTests(TestAppFactory factory) => _factory = factory;

    private static DateOnly Day =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime).AddDays(14);

    private static string PageFor(int requestId) => $"/Reception/Triage/Confirm/{requestId}";
    private static string DeclineUrl(int requestId) => $"/Reception/Triage/Decline/{requestId}";

    // ---- Who can get in ----

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.NoSuitableSlot));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        AssertUnchanged(s, AppointmentRequestStatuses.Pending);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var s = await CreateScenarioAsync();
        var client = TestUsers.CreateClient(_factory);

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.NoSuitableSlot));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        AssertUnchanged(s, AppointmentRequestStatuses.Pending);
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.NoSuitableSlot));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertUnchanged(s, AppointmentRequestStatuses.Pending);
    }

    // ---- The form ----

    [Fact]
    public async Task PendingRequest_ShowsLabelledDeclineForm_WithAntiForgeryToken()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(PageFor(s.RequestId));
        var form = DeclineFormOf(html, s.RequestId);

        Assert.NotNull(form);
        Assert.Contains("<label for=\"decline-reason\"", form);
        Assert.Contains("<select id=\"decline-reason\" name=\"declineReason\"", form);
        foreach (var reason in DeclineReasons.All)
            Assert.Contains($"<option value=\"{reason}\">", form);
        Assert.Contains("name=\"__RequestVerificationToken\"", form);
    }

    [Theory]
    [InlineData(AppointmentRequestStatuses.Confirmed)]
    [InlineData(AppointmentRequestStatuses.Declined)]
    [InlineData(AppointmentRequestStatuses.Cancelled)]
    public async Task HandledRequest_HasNoDeclineForm(string status)
    {
        var s = await CreateScenarioAsync(status);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(PageFor(s.RequestId));

        Assert.Contains("already been handled", html);
        Assert.Null(DeclineFormOf(html, s.RequestId));
        Assert.DoesNotContain("name=\"declineReason\"", html);
    }

    // ---- Declining ----

    [Fact]
    public async Task Receptionist_DeclinesPendingRequest_SavesReason_AndRedirectsWithMessage()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.WrongFacility, token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Reception/Triage", response.Headers.Location!.OriginalString);
        var saved = RequestOf(s.RequestId);
        Assert.Equal(AppointmentRequestStatuses.Declined, saved.Status);
        Assert.Equal(DeclineReasons.WrongFacility, saved.DeclineReason);

        // The list shows the message once, and the request has left the list.
        var list = await client.GetStringAsync("/Reception/Triage");
        Assert.Contains($"Request {s.Reference} has been declined.", list);
        Assert.DoesNotContain($"Confirm/{s.RequestId}\"", list);
    }

    [Theory]
    [InlineData(AppointmentRequestStatuses.Confirmed)]
    [InlineData(AppointmentRequestStatuses.Declined)]
    [InlineData(AppointmentRequestStatuses.Cancelled)]
    public async Task HandledRequest_CannotBeDeclined_AndNothingChanges(string status)
    {
        var s = await CreateScenarioAsync(status);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, await CreateScenarioAsync());

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.Other, token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"This request has already been handled (status: {status}).", html);
        AssertUnchanged(s, status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Made-up reason")]
    [InlineData("no suitable slot")]   // must match a fixed reason exactly
    public async Task EmptyOrUnknownReason_IsRefused_NextToTheField(string reason)
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(DeclineUrl(s.RequestId), Form(reason, token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<div id=\"decline-reason-error\" class=\"invalid-feedback d-block\">Choose a reason from the list.</div>", html);
        Assert.Contains("aria-describedby=\"decline-reason-error\"", html);
        AssertUnchanged(s, AppointmentRequestStatuses.Pending);
    }

    [Fact]
    public async Task MissingReasonField_IsRefused()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(DeclineUrl(s.RequestId), new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Choose a reason from the list.", await response.Content.ReadAsStringAsync());
        AssertUnchanged(s, AppointmentRequestStatuses.Pending);
    }

    [Fact]
    public async Task UnknownRequest_Gives404()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(DeclineUrl(999_999), Form(DeclineReasons.Other, token));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- Audit ----

    [Fact]
    public async Task Decline_WritesExactlyOneAuditRow_WithReferenceAndReasonOnly()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        await client.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.NeedsUrgentCare, token));

        var audit = Assert.Single(AuditRowsFor(s.Reference));
        Assert.Equal(AuditAction.RequestDeclined, audit.Action);
        Assert.Equal($"Declined request {s.Reference}. Reason: {DeclineReasons.NeedsUrgentCare}", audit.Summary);
        Assert.DoesNotContain(s.PatientName, audit.Summary);
        Assert.DoesNotContain(ReasonWords, audit.Summary);
        Assert.Null(audit.TargetUserId);
        Assert.Equal("Request declined", AuditService.Label(AuditAction.RequestDeclined));
    }

    // ---- What the patient sees ----

    [Fact]
    public async Task Patient_SeesDeclinedAndTheReason_OnMyRequests_AnotherPatientDoesNot()
    {
        var s = await CreateScenarioAsync();
        var other = await CreateScenarioAsync();
        var staff = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(staff, s);
        var decline = await staff.PostAsync(DeclineUrl(s.RequestId), Form(DeclineReasons.DuplicateRequest, token));
        Assert.Equal(HttpStatusCode.Redirect, decline.StatusCode);

        var html = await PatientRequestsPageAsync(s.PatientEmail);
        var row = RowFor(html, s.Reference);
        Assert.NotNull(row);
        Assert.Contains("<span>Declined</span>", row);
        Assert.Contains($"Reason: {DeclineReasons.DuplicateRequest}", row);

        var otherHtml = await PatientRequestsPageAsync(other.PatientEmail);
        Assert.DoesNotContain(s.Reference, otherHtml);
        Assert.DoesNotContain($"Reason: {DeclineReasons.DuplicateRequest}", otherHtml);
        Assert.Contains(other.Reference, otherHtml);                // their own, still pending, no reason
        Assert.DoesNotContain("Reason:", RowFor(otherHtml, other.Reference)!);
    }

    // ---- Two receptionists at once (service level, so the timing can be forced) ----

    // Another receptionist confirms the request after we read it but before our save.
    // The Status concurrency token stops our save: friendly message, nothing overwritten, no audit.
    [Fact]
    public async Task Race_RequestChangedJustBeforeSave_GivesFriendlyMessage_AndNoAudit()
    {
        var interceptor = new OneShotInterceptor();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("DeclineRace-" + Guid.NewGuid())
            .AddInterceptors(interceptor)
            .Options;

        using (var seed = new ApplicationDbContext(options))
        {
            seed.Facilities.Add(new Facility { Id = 1, Name = "Race Test Clinic", Location = "Test Town" });
            seed.Patients.Add(new Patient
            {
                Id = 1, FullName = "Race Patient", IdType = "Passport", IdNumber = "RACE0002",
                DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "race-user"
            });
            seed.AppointmentRequests.Add(new AppointmentRequest
            {
                Id = 1, TrackingReference = "MCT-RACE-000002", FacilityId = 1,
                TargetDate = Day, Reason = "Synthetic race reason", PatientId = 1
            });
            seed.SaveChanges();
        }

        interceptor.Arm<AppointmentRequest>(() =>
        {
            // "The other receptionist": a separate context saves the request as Confirmed.
            using var other = new ApplicationDbContext(options);
            other.AppointmentRequests.Single(r => r.Id == 1).Status = AppointmentRequestStatuses.Confirmed;
            other.SaveChanges();
        });

        using var db = new ApplicationDbContext(options);
        var service = new TriageService(db, new ClinicTime(TimeProvider.System), new AuditService(db));

        var outcome = await service.DeclineRequestAsync(1, DeclineReasons.NoSuitableSlot, "race-actor");

        Assert.Equal(DeclineOutcomeKind.ChangedByOther, outcome.Kind);
        Assert.Equal("This request was just changed by someone else. Refresh and check its status.", outcome.Message);
        using var check = new ApplicationDbContext(options);
        var request = check.AppointmentRequests.Single();
        Assert.Equal(AppointmentRequestStatuses.Confirmed, request.Status);
        Assert.Null(request.DeclineReason);
        Assert.Empty(check.AuditEntries.ToList());
    }

    // Runs an action once, just before the first save that adds or changes an entity of the armed type.
    private sealed class OneShotInterceptor : SaveChangesInterceptor
    {
        private Type? _trigger;
        private Action? _action;

        public void Arm<T>(Action action)
        {
            _trigger = typeof(T);
            _action = action;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_action is not null && eventData.Context!.ChangeTracker.Entries()
                    .Any(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.GetType() == _trigger))
            {
                var action = _action;
                _action = null;   // disarm first: the action saves too
                action();
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    // ---- Helpers ----

    private sealed record Scenario(int RequestId, string Reference, string PatientName, string PatientEmail);

    // A facility, a patient, and one request for Day.
    private async Task<Scenario> CreateScenarioAsync(string status = AppointmentRequestStatuses.Pending)
    {
        var facilityId = WithDb(db =>
        {
            var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location" };
            db.Facilities.Add(facility);
            db.SaveChanges();
            return facility.Id;
        });

        var patientName = "Synthetic Patient " + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, patientName, "TEST" + Suffix());
        var patientId = WithDb(db => db.Patients.Single(p => p.ApplicationUser.Email == email).Id);

        var reference = "MCT-TEST-" + Suffix();
        var requestId = WithDb(db =>
        {
            var request = new AppointmentRequest
            {
                TrackingReference = reference,
                Status = status,
                FacilityId = facilityId,
                TargetDate = Day,
                Reason = Reason,
                PatientId = patientId
            };
            db.AppointmentRequests.Add(request);
            db.SaveChanges();
            return request.Id;
        });

        return new Scenario(requestId, reference, patientName, email);
    }

    // The anti-forgery token from the confirm page (same token works for any form).
    private static async Task<string> TokenAsync(HttpClient client, Scenario s) =>
        TestUsers.AntiforgeryToken(await client.GetStringAsync(PageFor(s.RequestId)));

    private static FormUrlEncodedContent Form(string declineReason, string? token = null)
    {
        var fields = new Dictionary<string, string> { ["declineReason"] = declineReason };
        if (token is not null) fields["__RequestVerificationToken"] = token;
        return new FormUrlEncodedContent(fields);
    }

    // The <form> that posts to the decline URL, or null if the page has none.
    private static string? DeclineFormOf(string html, int requestId)
    {
        var match = Regex.Match(html,
            $"<form[^>]*action=\"{Regex.Escape(DeclineUrl(requestId))}\"[^>]*>.*?</form>", RegexOptions.Singleline);
        return match.Success ? match.Value : null;
    }

    // The <tr> on "My requests" that holds the reference, or null.
    private static string? RowFor(string html, string reference)
    {
        var match = Regex.Match(html, $"<tr>(?:(?!</tr>).)*{Regex.Escape(reference)}.*?</tr>", RegexOptions.Singleline);
        return match.Success ? match.Value : null;
    }

    private async Task<string> PatientRequestsPageAsync(string email)
    {
        var patient = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(patient, email, TestUsers.Password)).StatusCode);
        return await patient.GetStringAsync("/AppointmentRequests");
    }

    private void AssertUnchanged(Scenario s, string expectedStatus)
    {
        var request = RequestOf(s.RequestId);
        Assert.Equal(expectedStatus, request.Status);
        Assert.Null(request.DeclineReason);
        Assert.Empty(AuditRowsFor(s.Reference));
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = work(db);
        db.SaveChanges();
        return result;
    }

    private AppointmentRequest RequestOf(int requestId) =>
        WithDb(db => db.AppointmentRequests.AsNoTracking().Single(r => r.Id == requestId));

    private List<AuditEntry> AuditRowsFor(string reference) =>
        WithDb(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditAction.RequestDeclined && a.Summary.Contains(reference)).ToList());
}
