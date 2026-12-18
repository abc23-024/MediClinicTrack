using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// US05 (5.4, credit Munashe): the patient's own dashboard at /Patient, plus the patient
// workspace shell on the request pages. All names, ID numbers and facilities are synthetic.
public class PatientDashboardTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Patient";
    private readonly TestAppFactory _factory;

    public PatientDashboardTests(TestAppFactory factory) => _factory = factory;

    // Same "now" as the app: Botswana clinic time (UTC+2). Appointments are stored in clinic time.
    private static DateTime ClinicNow => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime;

    // ---- Who can open the page ----

    [Fact]
    public async Task Patient_CanOpenDashboard_InTheWorkspaceShell()
    {
        var (client, _, _) = await SignedInPatientAsync();

        var response = await client.GetAsync(Page);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Contains("<span class=\"user-chip-role\">Patient</span>", html);
        Assert.Contains("href=\"/AppointmentRequests/Create\"", html);
        Assert.Contains("href=\"/AppointmentRequests\"", html);
        Assert.Contains("aria-label=\"Sign out\"", html);   // sign-out stays available
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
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
    public async Task DashboardRoute_SendsPatientToPatientDashboard()
    {
        var (client, _, _) = await SignedInPatientAsync();

        var response = await client.GetAsync("/Dashboard");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Page, response.Headers.Location!.OriginalString);
    }

    // The holding page is kept only for an account with no role, and still lets them sign out.
    [Fact]
    public async Task AccountWithNoRole_StillGetsHoldingPage_WithSignOut()
    {
        var email = await CreateUserWithoutRoleAsync();
        var client = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(client, email, TestUsers.Password);

        var response = await client.GetAsync("/Dashboard");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Your account has not been set up with a role yet.", html);
        Assert.Contains("Sign out", html);
    }

    // ---- Upcoming appointments ----

    [Fact]
    public async Task Upcoming_ShowsOnlyThisPatientsAppointments()
    {
        var facilityId = AddFacility();
        var (clientA, _, patientA) = await SignedInPatientAsync();
        var (_, _, patientB) = await SignedInPatientAsync();
        var mine = AddPractitioner(facilityId);
        var theirs = AddPractitioner(facilityId);
        AddAppointment(patientA, mine.Id, ClinicNow.AddDays(2));
        AddAppointment(patientB, theirs.Id, ClinicNow.AddDays(1));

        var upcoming = UpcomingSection(await clientA.GetStringAsync(Page));

        Assert.Contains(mine.Name, upcoming);
        Assert.DoesNotContain(theirs.Name, upcoming);
    }

    [Fact]
    public async Task Upcoming_LeavesOutPast_Cancelled_Completed_AndMissed()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var future = AddPractitioner(facilityId);
        var past = AddPractitioner(facilityId);
        var cancelled = AddPractitioner(facilityId);
        var completed = AddPractitioner(facilityId);
        var missed = AddPractitioner(facilityId);
        AddAppointment(patientId, future.Id, ClinicNow.AddDays(3));
        AddAppointment(patientId, past.Id, ClinicNow.AddHours(-2));   // still "Scheduled", but in the past
        AddAppointment(patientId, cancelled.Id, ClinicNow.AddDays(3), AppointmentStatuses.Cancelled);
        AddAppointment(patientId, completed.Id, ClinicNow.AddDays(3), AppointmentStatuses.Completed);
        AddAppointment(patientId, missed.Id, ClinicNow.AddDays(3), AppointmentStatuses.Missed);

        var upcoming = UpcomingSection(await client.GetStringAsync(Page));

        Assert.Contains(future.Name, upcoming);
        Assert.DoesNotContain(past.Name, upcoming);
        Assert.DoesNotContain(cancelled.Name, upcoming);
        Assert.DoesNotContain(completed.Name, upcoming);
        Assert.DoesNotContain(missed.Name, upcoming);
    }

    [Fact]
    public async Task Upcoming_SoonestFirst_WithTimePractitionerAndFacility()
    {
        var facilityName = "Synthetic Clinic " + Suffix();
        var facilityId = AddFacility(facilityName);
        var (client, _, patientId) = await SignedInPatientAsync();
        var later = AddPractitioner(facilityId);
        var soonest = AddPractitioner(facilityId);
        var middle = AddPractitioner(facilityId);
        var soonestStart = ClinicNow.Date.AddDays(1).AddHours(9);   // tomorrow 09:00
        AddAppointment(patientId, later.Id, ClinicNow.Date.AddDays(10).AddHours(14));
        AddAppointment(patientId, soonest.Id, soonestStart);
        AddAppointment(patientId, middle.Id, ClinicNow.Date.AddDays(4).AddHours(11));

        var upcoming = UpcomingSection(await client.GetStringAsync(Page));

        Assert.True(upcoming.IndexOf(soonest.Name) < upcoming.IndexOf(middle.Name), "Soonest should come first.");
        Assert.True(upcoming.IndexOf(middle.Name) < upcoming.IndexOf(later.Name), "Later should come last.");
        Assert.Contains(facilityName, upcoming);
        Assert.Contains("09:00 to 09:20", upcoming);
        Assert.Contains($"datetime=\"{soonestStart:yyyy-MM-dd}\"", upcoming);
    }

    // C4: a booked follow-up appears in the patient's upcoming appointments with its own label.
    [Fact]
    public async Task Upcoming_BookedFollowUp_IsLabelledFollowUp()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var practitioner = AddPractitioner(facilityId);

        var clinicianEmail = await TestUsers.CreateAsync(_factory, "Clinician");
        var clinicianUserId = WithDb(db =>
            db.Users.Single(u => u.Email == clinicianEmail).Id);

        var appointmentIds = WithDb(db =>
        {
            var originalAppointment = new Appointment
            {
                PatientId = patientId,
                PractitionerId = practitioner.Id,
                StartTime = ClinicNow.AddDays(-5),
                EndTime = ClinicNow.AddDays(-5).AddMinutes(20),
                Status = AppointmentStatuses.Completed
            };

            var bookedFollowUp = new Appointment
            {
                PatientId = patientId,
                PractitionerId = practitioner.Id,
                StartTime = ClinicNow.AddDays(3),
                EndTime = ClinicNow.AddDays(3).AddMinutes(20),
                Status = AppointmentStatuses.Scheduled
            };

            var ordinaryAppointment = new Appointment
            {
                PatientId = patientId,
                PractitionerId = practitioner.Id,
                StartTime = ClinicNow.AddDays(5),
                EndTime = ClinicNow.AddDays(5).AddMinutes(20),
                Status = AppointmentStatuses.Scheduled
            };

            db.Appointments.AddRange(originalAppointment, bookedFollowUp, ordinaryAppointment);
            db.SaveChanges();

            return (OriginalId: originalAppointment.Id, FollowUpId: bookedFollowUp.Id);
        });

        WithDb(db =>
        {
            db.FollowUps.Add(new FollowUp
            {
                AppointmentId = appointmentIds.OriginalId,
                DueBy = DateOnly.FromDateTime(ClinicNow.AddDays(2)),
                Status = FollowUpStatuses.Booked,
                BookedAppointmentId = appointmentIds.FollowUpId,
                CreatedByUserId = clinicianUserId
            });

            return 0;
        });

        var upcoming = UpcomingSection(await client.GetStringAsync(Page));
        var followUpRow = RowFor(upcoming, ClinicNow.AddDays(3));
        var ordinaryRow = RowFor(upcoming, ClinicNow.AddDays(5));

        Assert.Contains(">Follow-up<", followUpRow);
        Assert.Contains(">Appointment<", ordinaryRow);
        Assert.DoesNotContain("Follow-up", ordinaryRow);
    }

    // The one table row for an appointment on this date.
    private static string RowFor(string section, DateTime date) =>
        Assert.Single(section.Split("</tr>"),
            row => row.Contains($"datetime=\"{date:yyyy-MM-dd}\""));

    // ---- Recent requests ----

    [Fact]
    public async Task RecentRequests_NewestFive_OwnOnly_WithPendingShownAsPendingReview()
    {
        var facilityId = AddFacility();
        var (client, _, patientA) = await SignedInPatientAsync();
        var (_, _, patientB) = await SignedInPatientAsync();
        var start = DateTime.UtcNow.AddDays(-10);
        // Six requests for A: index 0 is the oldest, index 5 the newest.
        var references = Enumerable.Range(0, 6)
            .Select(i => AddRequest(patientA, facilityId, start.AddHours(i)))
            .ToList();
        var otherPatients = AddRequest(patientB, facilityId, DateTime.UtcNow);

        var html = await client.GetStringAsync(Page);
        var recent = RequestsSection(html);

        Assert.DoesNotContain(references[0], recent);   // the oldest of six is left out
        for (var i = 5; i > 1; i--)
            Assert.True(recent.IndexOf(references[i]) < recent.IndexOf(references[i - 1]), "Newest should come first.");
        Assert.DoesNotContain(otherPatients, html);
        Assert.Contains("Pending review", recent);
        Assert.DoesNotContain(">Pending<", recent);
    }

    // Both lists use the shared _StatusPill (soft tint + dot + word), not a row-class trick.
    [Fact]
    public async Task RecentRequests_AndPastAppointments_UseTheSharedStatusPill()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var practitioner = AddPractitioner(facilityId);
        AddAppointment(patientId, practitioner.Id, ClinicNow.AddDays(-2), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitioner.Id, ClinicNow.AddDays(-1), AppointmentStatuses.Missed);
        AddRequest(patientId, facilityId, DateTime.UtcNow);
        AddRequest(patientId, facilityId, DateTime.UtcNow.AddMinutes(-5), AppointmentRequestStatuses.Declined, DeclineReasons.WrongFacility);

        var html = await client.GetStringAsync(Page);
        var requests = TableById(html, "requests-table");
        var past = TableById(html, "past-table");

        Assert.Matches(PillCell("status-wait", "Pending review"), requests);
        Assert.Contains("<span class=\"status status-bad\"><span>Declined</span></span>", requests);
        Assert.Matches(PillCell("status-ok", "Attended"), past);
        Assert.Contains("<span class=\"status status-bad\"><span>Did not attend</span></span>", past);
        Assert.DoesNotContain("lr-status-", html);   // the old row-class pill is gone
    }

    // The card/list tables keep their header row and carry ARIA roles, so screen readers still
    // get a table even though the CSS draws them as blocks.
    [Fact]
    public async Task CardAndListTables_KeepHeaders_AndTableRoles()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var practitioner = AddPractitioner(facilityId);
        AddAppointment(patientId, practitioner.Id, ClinicNow.AddDays(2));
        AddAppointment(patientId, practitioner.Id, ClinicNow.AddDays(-2), AppointmentStatuses.Completed);
        AddRequest(patientId, facilityId, DateTime.UtcNow);

        var html = await client.GetStringAsync(Page);

        foreach (var id in new[] { "upcoming-table", "requests-table", "past-table" })
        {
            var table = TableById(html, id);
            Assert.Contains("role=\"table\"", table);
            Assert.Contains("<thead role=\"rowgroup\">", table);
            Assert.Contains("<tbody role=\"rowgroup\">", table);
            Assert.Contains("<th scope=\"col\" role=\"columnheader\">", table);
            Assert.Contains("<tr role=\"row\">", table);
            Assert.Contains("role=\"cell\"", table);
        }
    }

    // Task A1 on the dashboard: a declined request shows its reason, like "My requests",
    // and only to the patient who made it.
    [Fact]
    public async Task RecentRequests_DeclinedRequest_ShowsReason_OnlyToItsOwner()
    {
        var facilityId = AddFacility();
        var (owner, _, ownerId) = await SignedInPatientAsync();
        var (other, _, _) = await SignedInPatientAsync();
        var declined = AddRequest(ownerId, facilityId, DateTime.UtcNow,
            AppointmentRequestStatuses.Declined, DeclineReasons.NeedsUrgentCare);

        var ownerRecent = RequestsSection(await owner.GetStringAsync(Page));
        var otherHtml = await other.GetStringAsync(Page);

        var row = Assert.Single(ownerRecent.Split("</tr>"), r => r.Contains(declined));
        Assert.Contains("<span class=\"row-muted decline-reason\">Reason: Needs urgent care elsewhere</span>", row);
        Assert.DoesNotContain(declined, otherHtml);
        Assert.DoesNotContain("Needs urgent care elsewhere", otherHtml);
    }

    // ---- Empty states ----

    [Fact]
    public async Task NewPatient_SeesBothEmptyStates_WithARequestButton()
    {
        var (client, _, _) = await SignedInPatientAsync();

        var html = await client.GetStringAsync(Page);

        var upcoming = UpcomingSection(html);
        Assert.Contains("id=\"upcoming-empty\"", upcoming);
        Assert.Contains("You have no upcoming appointments.", upcoming);
        Assert.Contains("href=\"/AppointmentRequests/Create\"", upcoming);
        Assert.Contains("id=\"requests-empty\"", RequestsSection(html));
        Assert.DoesNotContain("id=\"upcoming-table\"", html);
        Assert.DoesNotContain("id=\"requests-table\"", html);
    }

    // A Patient-role account with no Patient record gets a clear message, not an error page.
    [Fact]
    public async Task AccountWithNoPatientRecord_GetsAClearMessage()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Patient");

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"no-patient-record\"", await response.Content.ReadAsStringAsync());
    }

    // ---- Restyled request pages ----

    [Theory]
    [InlineData("/AppointmentRequests/Create")]
    [InlineData("/AppointmentRequests")]
    public async Task RequestPages_UseTheWorkspaceShell_AndMarkTheirMenuItem(string page)
    {
        var (client, _, _) = await SignedInPatientAsync();

        var html = await client.GetStringAsync(page);

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Contains("class=\"dash-header\"", html);
        Assert.DoesNotContain("style=\"", RenderBodyOf(html));   // no inline styles in the page itself
        Assert.Contains(System.Text.RegularExpressions.Regex.Matches(html, "<a [^>]*>"),
            m => m.Value.Contains("class=\"app-nav-link active\"") && m.Value.Contains($"href=\"{page}\""));
    }

    // Same wording on every page a patient sees a request on. Display only: the database keeps "Pending".
    [Fact]
    public async Task MyRequests_AndSubmitted_ShowPendingAsPendingReview_ButStoreItAsPending()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var pending = AddRequest(patientId, facilityId, DateTime.UtcNow);
        var confirmed = AddRequest(patientId, facilityId, DateTime.UtcNow.AddMinutes(-5), AppointmentRequestStatuses.Confirmed);

        var myRequests = await client.GetStringAsync("/AppointmentRequests");
        var submitted = await client.GetStringAsync("/AppointmentRequests/Submitted?reference=" + pending);

        Assert.Contains(">Pending review<", myRequests);
        Assert.DoesNotContain(">Pending<", myRequests);
        Assert.Contains(">Confirmed<", myRequests);   // other statuses are shown as they are
        Assert.Contains(">Pending review<", submitted);
        Assert.DoesNotContain(">Pending<", submitted);

        Assert.Equal(AppointmentRequestStatuses.Pending,
            WithDb(db => db.AppointmentRequests.Single(r => r.TrackingReference == pending).Status));
        Assert.Equal(AppointmentRequestStatuses.Confirmed,
            WithDb(db => db.AppointmentRequests.Single(r => r.TrackingReference == confirmed).Status));
    }

    // CreatedAt is stored in UTC; 23:30 UTC is already the next day in Botswana (UTC+2).
    [Fact]
    public async Task MyRequests_ShowsSubmittedAsTheClinicDate()
    {
        var facilityId = AddFacility();
        var (client, _, patientId) = await SignedInPatientAsync();
        var createdUtc = new DateTime(2026, 11, 30, 23, 30, 0, DateTimeKind.Utc);
        AddRequest(patientId, facilityId, createdUtc);

        var html = await client.GetStringAsync("/AppointmentRequests");

        Assert.Contains("01 Dec 2026", html);
        Assert.DoesNotContain("30 Nov 2026", html);
    }

    // ---- Helpers ----

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // The part of the page between the "Upcoming appointments" heading and the "Recent requests" heading.
    private static string UpcomingSection(string html)
    {
        var start = html.IndexOf("id=\"upcoming-heading\"", StringComparison.Ordinal);
        var end = html.IndexOf("id=\"requests-heading\"", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "Upcoming section not found.");
        return html[start..end];
    }

    private static string RequestsSection(string html)
    {
        var start = html.IndexOf("id=\"requests-heading\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "Recent requests section not found.");
        return html[start..];
    }

    // A status cell holding exactly one _StatusPill (the partial adds whitespace around it).
    private static string PillCell(string tone, string word) =>
        $"<td class=\"lr-side\" role=\"cell\">\\s*<span class=\"status {tone}\"><span>{word}</span></span>\\s*</td>";

    // The whole <table> with this id.
    private static string TableById(string html, string id)
    {
        var match = System.Text.RegularExpressions.Regex.Match(html, $"<table[^>]*id=\"{id}\"[\\s\\S]*?</table>");
        Assert.True(match.Success, $"Table {id} not found.");
        return match.Value;
    }

    // Only what the view put inside <main>, so layout markup doesn't count.
    private static string RenderBodyOf(string html)
    {
        var start = html.IndexOf("<main", StringComparison.Ordinal);
        var end = html.IndexOf("</main>", StringComparison.Ordinal);
        return html[start..end];
    }

    private async Task<(HttpClient Client, string Email, int PatientId)> SignedInPatientAsync()
    {
        var email = await TestUsers.CreatePatientAsync(_factory, "Synthetic Patient", "TEST" + Suffix());
        var client = TestUsers.CreateClient(_factory);
        var login = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patientId = db.Patients.Single(p => p.ApplicationUser.Email == email).Id;
        return (client, email, patientId);
    }

    private async Task<string> CreateUserWithoutRoleAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"norole-{Guid.NewGuid():N}@example.test";
        var created = await users.CreateAsync(
            new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, IsActive = true },
            TestUsers.Password);
        Assert.True(created.Succeeded);
        return email;
    }

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = work(db);
        db.SaveChanges();
        return result;
    }

    private int AddFacility(string? name = null) => WithDb(db =>
    {
        var facility = new Facility { Name = name ?? "Synthetic Clinic " + Suffix(), Location = "Test Location" };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    });

    // Each practitioner has a unique name, so a test can tell which appointment is on the page.
    private (int Id, string Name) AddPractitioner(int facilityId) => WithDb(db =>
    {
        var practitioner = new Practitioner
        {
            FullName = "Synthetic Practitioner " + Suffix(),
            Specialty = "General",
            FacilityId = facilityId
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        return (practitioner.Id, practitioner.FullName);
    });

    private void AddAppointment(int patientId, int practitionerId, DateTime start,
        string status = AppointmentStatuses.Scheduled) => WithDb(db =>
    {
        db.Appointments.Add(new Appointment
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status
        });
        return 0;
    });

    // Returns the tracking reference. Status is Pending unless given.
    private string AddRequest(int patientId, int facilityId, DateTime createdAtUtc,
        string status = AppointmentRequestStatuses.Pending, string? declineReason = null) => WithDb(db =>
    {
        var reference = "MCT-20261201-" + Suffix()[..6];
        db.AppointmentRequests.Add(new AppointmentRequest
        {
            TrackingReference = reference,
            Status = status,
            DeclineReason = declineReason,
            FacilityId = facilityId,
            TargetDate = DateOnly.FromDateTime(ClinicNow).AddDays(5),
            Reason = "Synthetic reason",
            PatientId = patientId,
            CreatedAt = createdAtUtc
        });
        return reference;
    });
}