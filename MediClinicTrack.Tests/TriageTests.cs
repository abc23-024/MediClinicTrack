using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// US05 task 5.1 (Mpho, PR #33): the reception triage list at /Reception/Triage.
// The Confirm page (5.2) is covered in ConfirmTests.cs; here it is only used to produce
// the one-time success message on the list.
//
// Every test gets its OWN fresh in-memory database (new TestAppFactory per test), because
// counts, ordering, paging and "nothing waiting" all depend on what else is in the table.
// All names, references and reasons are synthetic.
public class TriageTests : IDisposable
{
    private const string ListUrl = "/Reception/Triage";
    private const string RowLinkText = "Review and confirm<span";   // once per row in the table

    private readonly TestAppFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    // Two weeks from today in clinic time (UTC+2), like ConfirmTests, so slots are in the future.
    private static DateOnly Day =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime).AddDays(14);

    // ---- Who can get in ----

    [Fact]
    public async Task Receptionist_CanOpenList_InWorkspaceShell_WithMenuItemMarkedCurrent()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync(ListUrl);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Appointment requests to review", html);
        Assert.Contains("id=\"app-sidebar\"", html);                    // staff workspace shell
        Assert.Contains("aria-label=\"Main navigation\"", html);
        Assert.True(IsCurrentPage(html, ListUrl), "The 'Appointment requests' menu item should be marked current.");
        Assert.Contains("<label for=\"triage-facility\"", html);        // visible labels on the filters
        Assert.Contains("<label for=\"triage-date\"", html);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(ListUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var client = TestUsers.CreateClient(_factory);

        var response = await client.GetAsync(ListUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---- What is listed, and in what order ----

    [Fact]
    public async Task OnlyPendingRequests_AreListed()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var pending = AddRequest(patient, facility, Day);
        var confirmed = AddRequest(patient, facility, Day, status: AppointmentRequestStatuses.Confirmed);
        var declined = AddRequest(patient, facility, Day, status: AppointmentRequestStatuses.Declined);
        var cancelled = AddRequest(patient, facility, Day, status: AppointmentRequestStatuses.Cancelled);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(ListUrl);

        Assert.Contains(pending.Reference, html);
        Assert.DoesNotContain(confirmed.Reference, html);
        Assert.DoesNotContain(declined.Reference, html);
        Assert.DoesNotContain(cancelled.Reference, html);
        Assert.Equal(1, RowCount(html));
        Assert.Contains("1 request pending review", html);
    }

    [Fact]
    public async Task Requests_AreListedOldestFirst()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var now = DateTime.UtcNow;
        // Added in a mixed order so the Id order is NOT the CreatedAt order.
        var middle = AddRequest(patient, facility, Day, createdAt: now.AddDays(-2));
        var newest = AddRequest(patient, facility, Day, createdAt: now.AddHours(-1));
        var oldest = AddRequest(patient, facility, Day, createdAt: now.AddDays(-5));
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(ListUrl);

        var references = RowReferences(html);
        Assert.Equal(new[] { oldest.Reference, middle.Reference, newest.Reference }, references);
    }

    // ---- Filters ----

    [Fact]
    public async Task FacilityFilter_ShowsOnlyThatFacility_AndOffersClearFilters()
    {
        var patient = await AddPatientAsync();
        var clinicA = AddFacility();
        var clinicB = AddFacility();
        var inA = AddRequest(patient, clinicA, Day);
        var inB = AddRequest(patient, clinicB, Day);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{ListUrl}?facilityId={clinicA}");

        Assert.Contains(inA.Reference, html);
        Assert.DoesNotContain(inB.Reference, html);
        Assert.Contains("1 request pending review with these filters", html);
        Assert.Contains(">Clear filters</a>", html);
    }

    [Fact]
    public async Task DateFilter_ShowsOnlyThatRequestedDate()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var onDay = AddRequest(patient, facility, Day);
        var dayAfter = AddRequest(patient, facility, Day.AddDays(1));
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{ListUrl}?date={Day:yyyy-MM-dd}");

        Assert.Contains(onDay.Reference, html);
        Assert.DoesNotContain(dayAfter.Reference, html);
        Assert.Contains($"value=\"{Day:yyyy-MM-dd}\"", html);   // the date box keeps the chosen date
        Assert.Contains(">Clear filters</a>", html);
    }

    [Fact]
    public async Task FacilityAndDateFilters_Together_ShowOnlyRequestsMatchingBoth()
    {
        var patient = await AddPatientAsync();
        var clinicA = AddFacility();
        var clinicB = AddFacility();
        var match = AddRequest(patient, clinicA, Day);
        var rightClinicWrongDay = AddRequest(patient, clinicA, Day.AddDays(1));
        var rightDayWrongClinic = AddRequest(patient, clinicB, Day);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{ListUrl}?facilityId={clinicA}&date={Day:yyyy-MM-dd}");

        Assert.Contains(match.Reference, html);
        Assert.DoesNotContain(rightClinicWrongDay.Reference, html);
        Assert.DoesNotContain(rightDayWrongClinic.Reference, html);
        Assert.Equal(1, RowCount(html));
        Assert.Contains(">Clear filters</a>", html);
    }

    [Fact]
    public async Task NoFilters_HasNoClearFiltersLink()
    {
        var patient = await AddPatientAsync();
        AddRequest(patient, AddFacility(), Day);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(ListUrl);

        Assert.DoesNotContain("Clear filters", html);
        Assert.DoesNotContain("with these filters", html);
    }

    [Theory]
    [InlineData("not-a-date")]
    [InlineData("2026-13-45")]
    [InlineData("10/12/2026")]
    [InlineData("1850-01-01")]   // outside the 2000-2100 range the service accepts
    public async Task InvalidDate_ShowsNotice_AndIgnoresTheDateFilter(string badDate)
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var onDay = AddRequest(patient, facility, Day);
        var otherDay = AddRequest(patient, facility, Day.AddDays(3));
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{ListUrl}?date={Uri.EscapeDataString(badDate)}");

        Assert.Contains("That date was not understood, so the date filter was ignored.", html);
        Assert.Contains(onDay.Reference, html);       // both shown: the date filter was dropped
        Assert.Contains(otherDay.Reference, html);
        Assert.DoesNotContain("Clear filters", html); // and it does not count as a filter
    }

    // ---- Reason preview ----

    [Fact]
    public void Preview_LongReason_IsCutTo80Characters_PlusEllipsis()
    {
        var reason = new string('a', 50) + " " + new string('b', 60);   // 111 characters

        var preview = TriageService.Preview(reason);

        Assert.Equal(reason[..80] + "…", preview);
        Assert.Equal(81, preview.Length);
    }

    [Fact]
    public void Preview_Exactly80Characters_HasNoEllipsis()
    {
        var reason = new string('c', 80);

        Assert.Equal(reason, TriageService.Preview(reason));
    }

    [Fact]
    public void Preview_CollapsesWhitespace_IncludingNewlinesAndTabs()
    {
        var preview = TriageService.Preview("  Synthetic   sore\r\n\r\nthroat\t\tand   cough  ");

        Assert.Equal("Synthetic sore throat and cough", preview);
    }

    [Fact]
    public void Preview_DoesNotLeaveASpaceBeforeTheEllipsis()
    {
        // Character 80 (index 79) is a space, so the cut ends on a space that must be trimmed.
        var reason = new string('d', 79) + " " + new string('e', 30);

        Assert.Equal(new string('d', 79) + "…", TriageService.Preview(reason));
    }

    [Fact]
    public async Task List_ShowsThePreview_NotTheFullReason()
    {
        var patient = await AddPatientAsync();
        var longReason = "Synthetic reason START " + new string('x', 100) + " SECRET-TAIL-WORDS";
        AddRequest(patient, AddFacility(), Day, reason: longReason);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = WebUtility.HtmlDecode(await client.GetStringAsync(ListUrl));

        Assert.Contains(TriageService.Preview(longReason), html);
        Assert.DoesNotContain("SECRET-TAIL-WORDS", html);
    }

    // ---- Paging ----

    [Fact]
    public async Task Paging_26Requests_Page1Has25_Page2Has1()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var start = DateTime.UtcNow.AddDays(-30);
        var requests = Enumerable.Range(0, 26)
            .Select(i => AddRequest(patient, facility, Day, createdAt: start.AddMinutes(i)))
            .ToList();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var page1 = await client.GetStringAsync(ListUrl);
        var page2 = await client.GetStringAsync($"{ListUrl}?page=2");

        Assert.Equal(25, RowCount(page1));
        Assert.Contains("Page 1 of 2", page1);
        Assert.Contains("Next page", page1);
        Assert.DoesNotContain("Previous page", page1);
        Assert.Contains("26 requests pending review", page1);

        Assert.Equal(1, RowCount(page2));
        Assert.Contains("Page 2 of 2", page2);
        Assert.Contains(requests[^1].Reference, page2);   // the newest is the one left over
        Assert.Contains("Previous page", page2);
        Assert.DoesNotContain("Next page", page2);
    }

    [Fact]
    public async Task Paging_PageBeyondTheEnd_ClampsToLastPage()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var start = DateTime.UtcNow.AddDays(-30);
        var requests = Enumerable.Range(0, 26)
            .Select(i => AddRequest(patient, facility, Day, createdAt: start.AddMinutes(i)))
            .ToList();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync($"{ListUrl}?page=99");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, RowCount(html));
        Assert.Contains("Page 2 of 2", html);
        Assert.Contains(requests[^1].Reference, html);
    }

    // ---- Audit ----

    [Fact]
    public async Task EachPageView_WritesExactlyOneTriageViewedEntry_WithFiltersButNoPatientDetails()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        const string reason = "Synthetic reason: AUDIT-CANARY ankle pain";
        var request = AddRequest(patient, facility, Day, reason: reason);
        var (client, receptionistId) = await SignedInReceptionistAsync();

        await client.GetStringAsync($"{ListUrl}?facilityId={facility}&date={Day:yyyy-MM-dd}");

        var entry = Assert.Single(TriageAuditEntries());
        Assert.Equal(receptionistId, entry.ActorUserId);
        Assert.Null(entry.TargetUserId);
        Assert.Contains($"facility {facility}", entry.Summary);
        Assert.Contains($"date {Day:yyyy-MM-dd}", entry.Summary);
        Assert.DoesNotContain(patient.Name, entry.Summary);
        Assert.DoesNotContain("AUDIT-CANARY", entry.Summary);
        Assert.DoesNotContain(request.Reference, entry.Summary);

        // A second page view (unfiltered) adds exactly one more entry.
        await client.GetStringAsync(ListUrl);

        var entries = TriageAuditEntries();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Summary == "Viewed the triage list (no filters)");
    }

    [Fact]
    public async Task RefusedRoles_DoNotWriteATriageViewedEntry()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Clinician");

        await client.GetAsync(ListUrl);

        Assert.Empty(TriageAuditEntries());
    }

    // ---- Empty states ----

    [Fact]
    public async Task NoRequestsAtAll_ShowsNothingWaitingMessage()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(ListUrl);

        Assert.Contains("No requests are waiting for review.", html);
        Assert.DoesNotContain("No pending requests match these filters", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public async Task NoRequestsMatchingFilters_ShowsNoMatchMessage_WithClearLink()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var emptyFacility = AddFacility();
        AddRequest(patient, facility, Day);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync($"{ListUrl}?facilityId={emptyFacility}");

        Assert.Contains("No pending requests match these filters.", html);
        Assert.Contains(">Clear the filters</a>", html);
        Assert.DoesNotContain("No requests are waiting for review.", html);
        Assert.DoesNotContain("<table", html);
    }

    // ---- Links to the Confirm page ----

    [Fact]
    public async Task EachRow_LinksToItsConfirmPage()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var first = AddRequest(patient, facility, Day);
        var second = AddRequest(patient, facility, Day.AddDays(1));
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(ListUrl);

        Assert.Contains($"href=\"/Reception/Triage/Confirm/{first.Id}\"", html);
        Assert.Contains($"href=\"/Reception/Triage/Confirm/{second.Id}\"", html);
        Assert.Equal(2, Regex.Matches(html, "href=\"/Reception/Triage/Confirm/\\d+\"").Count);
    }

    // ---- Success message after confirming ----

    [Fact]
    public async Task AfterConfirming_SuccessMessageShowsOnTheListOnce()
    {
        var patient = await AddPatientAsync();
        var facility = AddFacility();
        var practitionerId = AddPractitionerWithHours(facility);
        var request = AddRequest(patient, facility, Day);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var confirmUrl = $"/Reception/Triage/Confirm/{request.Id}";
        var token = TestUsers.AntiforgeryToken(
            await client.GetStringAsync($"{confirmUrl}?practitionerId={practitionerId}&date={Day:yyyy-MM-dd}"));
        var post = await client.PostAsync(confirmUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["practitionerId"] = practitionerId.ToString(),
            ["startTime"] = Day.ToDateTime(new TimeOnly(9, 0)).ToString("yyyy-MM-ddTHH:mm"),
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);

        var firstLoad = await client.GetStringAsync(ListUrl);
        var secondLoad = await client.GetStringAsync(ListUrl);

        Assert.Contains($"Request {request.Reference} is confirmed", firstLoad);
        Assert.DoesNotContain($"Request {request.Reference} is confirmed", secondLoad);
        Assert.Contains("No requests are waiting for review.", secondLoad);   // it left the list
    }

    // ---- Helpers ----

    private sealed record PatientInfo(int Id, string Name);
    private sealed record RequestInfo(int Id, string Reference);

    private async Task<PatientInfo> AddPatientAsync()
    {
        var name = "Synthetic Patient " + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, name, "TEST" + Suffix());
        var id = WithDb(db => db.Patients.Single(p => p.ApplicationUser.Email == email).Id);
        return new PatientInfo(id, name);
    }

    private int AddFacility() => WithDb(db =>
    {
        var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location" };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    });

    private RequestInfo AddRequest(PatientInfo patient, int facilityId, DateOnly targetDate,
        string status = AppointmentRequestStatuses.Pending, DateTime? createdAt = null,
        string reason = "Synthetic reason for visit: mild headache for two days")
    {
        var reference = "MCT-TEST-" + Suffix();
        return WithDb(db =>
        {
            var request = new AppointmentRequest
            {
                TrackingReference = reference,
                Status = status,
                FacilityId = facilityId,
                TargetDate = targetDate,
                Reason = reason,
                PatientId = patient.Id,
                CreatedAt = createdAt ?? DateTime.UtcNow
            };
            db.AppointmentRequests.Add(request);
            db.SaveChanges();
            return new RequestInfo(request.Id, reference);
        });
    }

    // An active practitioner at the facility, working 08:00-10:00 on Day in 20-minute slots.
    private int AddPractitionerWithHours(int facilityId) => WithDb(db =>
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
        db.SaveChanges();
        return practitioner.Id;
    });

    // Like TestUsers.SignedInClientAsync, but also returns the user id for the audit check.
    private async Task<(HttpClient Client, string UserId)> SignedInReceptionistAsync()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var client = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(client, email, TestUsers.Password)).StatusCode);
        return (client, WithDb(db => db.Users.Single(u => u.Email == email).Id));
    }

    private List<AuditEntry> TriageAuditEntries() =>
        WithDb(db => db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditAction.TriageViewed).ToList());

    private static int RowCount(string html) => Regex.Matches(html, Regex.Escape(RowLinkText)).Count;

    // The reference in each row's first cell, top to bottom.
    private static List<string> RowReferences(string html) =>
        Regex.Matches(html, "<th scope=\"row\" class=\"text-nowrap\">([^<]+)</th>")
            .Select(m => m.Groups[1].Value)
            .ToList();

    // Same check as WorkspaceLayoutTests: an active sidebar link with aria-current="page".
    private static bool IsCurrentPage(string html, string href) =>
        Regex.Matches(html, "<a [^>]*>").Any(m => m.Value.Contains("class=\"app-nav-link active\"")
            && m.Value.Contains("aria-current=\"page\"") && m.Value.Contains($"href=\"{href}\""));

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return work(db);
    }
}
