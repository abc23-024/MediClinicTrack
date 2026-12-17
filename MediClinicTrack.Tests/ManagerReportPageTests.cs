using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// The app with its clock fixed at 15 Dec 2026, 12:00 clinic time, so "today",
// the default range and "overdue" never depend on the day the tests run.
public class ManagerReportAppFactory : TestAppFactory
{
    public static readonly DateTime UtcNow = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(new FixedTimeProvider()));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }
}

// Task D2 (Manager report on the dashboard) and D4 (seeded totals, role checks). Synthetic data only.
public class ManagerReportPageTests : IClassFixture<ManagerReportAppFactory>
{
    private static readonly DateOnly Dec1 = new(2026, 12, 1);
    private static readonly DateTime Now = ManagerReportAppFactory.UtcNow;

    private readonly ManagerReportAppFactory _factory;

    public ManagerReportPageTests(ManagerReportAppFactory factory) => _factory = factory;

    // ================= D2-T1 / D4: seeded totals =================

    [Fact]
    public async Task D2T1_SeededTotals_AreShown_AndChangeWithFacilityAndDates()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Url(s.FacilityA, "2026-12-01", "2026-12-20"));

        Assert.Equal("10", Tile(html, "report-appointments"));
        Assert.Equal("6", Tile(html, "report-attended"));
        Assert.Equal("2", Tile(html, "report-did-not-attend"));
        Assert.Equal("2", Tile(html, "report-cancelled"));
        Assert.Equal("25%", Tile(html, "report-no-show-rate"));
        Assert.Equal("3", Tile(html, "report-pending"));
        Assert.Equal("2 days 3 hours", Tile(html, "report-oldest-wait"));
        Assert.Equal("2", Tile(html, "report-open-followups"));
        Assert.Equal("1", Tile(html, "report-overdue-followups"));
        Assert.Contains($"{s.FacilityAName}, 1 Dec to 20 Dec 2026", html);
        Assert.DoesNotContain("id=\"report-empty\"", html);
        // The filters keep what was asked for, so the URL can be bookmarked.
        Assert.Matches($"<option value=\"{s.FacilityA}\" selected=\"selected\">", html);
        Assert.Matches("id=\"report-from\"[^>]*value=\"2026-12-01\"", html);
        Assert.Matches("id=\"report-to\"[^>]*value=\"2026-12-20\"", html);

        // Another facility: its own numbers only.
        var other = await client.GetStringAsync(Url(s.FacilityB, "2026-12-01", "2026-12-20"));
        Assert.Equal("3", Tile(other, "report-appointments"));
        Assert.Equal("3", Tile(other, "report-did-not-attend"));
        Assert.Equal("100%", Tile(other, "report-no-show-rate"));
        Assert.Equal("1", Tile(other, "report-pending"));
        Assert.Equal("1", Tile(other, "report-open-followups"));

        // Narrower dates: days 1 to 5 only.
        var narrow = await client.GetStringAsync(Url(s.FacilityA, "2026-12-01", "2026-12-05"));
        Assert.Equal("5", Tile(narrow, "report-appointments"));
        Assert.Equal("5", Tile(narrow, "report-attended"));
        Assert.Equal("0", Tile(narrow, "report-did-not-attend"));
        Assert.Equal("0%", Tile(narrow, "report-no-show-rate"));
        Assert.Equal("1", Tile(narrow, "report-pending"));
        Assert.Equal("0", Tile(narrow, "report-open-followups"));
    }

    // ================= D2-T2: empty range =================

    [Fact]
    public async Task D2T2_EmptyRange_ShowsZeros_AndOnePlainSentence()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Url(s.FacilityA, "2030-01-01", "2030-01-31"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var id in new[] { "report-appointments", "report-attended", "report-did-not-attend", "report-cancelled",
                     "report-pending", "report-open-followups", "report-overdue-followups" })
            Assert.Equal("0", Tile(html, id));
        Assert.Equal("No attendance recorded", Tile(html, "report-no-show-rate"));
        Assert.Equal("No pending requests", Tile(html, "report-oldest-wait"));
        Assert.Contains("id=\"report-empty\"", html);
        Assert.Contains("No appointments, pending requests or open follow-ups for this facility in these dates.", html);
        Assert.Contains($"{s.FacilityAName}, 1 Jan to 31 Jan 2030", html);
    }

    // ================= Defaults and bad input =================

    [Fact]
    public async Task NoFilters_DefaultsToFirstActiveFacility_AndLast30Days()
    {
        await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync("/Manager");

        Assert.Matches("id=\"report-from\"[^>]*value=\"2026-11-16\"", html);
        Assert.Matches("id=\"report-to\"[^>]*value=\"2026-12-15\"", html);
        Assert.Contains("16 Nov to 15 Dec 2026", html);
        Assert.DoesNotContain("id=\"report-notice\"", html);

        // Active facilities come first, and the chosen one is the first option.
        var options = Regex.Matches(html, "<option value=\"\\d+\"( selected=\"selected\")?>([^<]*)</option>")
            .Select(m => (Selected: m.Groups[1].Success, Text: m.Groups[2].Value)).ToList();
        Assert.True(options[0].Selected);
        Assert.DoesNotContain("(inactive)", options[0].Text);
        var firstInactive = options.FindIndex(o => o.Text.EndsWith("(inactive)"));
        Assert.True(firstInactive > 0);
        Assert.All(options.Skip(firstInactive), o => Assert.EndsWith("(inactive)", o.Text));
    }

    [Theory]
    [InlineData("not-a-date", "2026-12-20")]
    [InlineData("2026-12-01", "31/12/2026")]
    [InlineData("2026-02-30", "")]
    public async Task UnreadableDates_FallBackToDefaults_WithANotice(string from, string to)
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Url(s.FacilityA, from, to));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"report-notice\"", html);
        Assert.Contains("A date was not understood, so the last 30 days are shown.", html);
        Assert.Matches("id=\"report-from\"[^>]*value=\"2026-11-16\"", html);
        Assert.Matches("id=\"report-to\"[^>]*value=\"2026-12-15\"", html);
        Assert.Contains($"{s.FacilityAName}, 16 Nov to 15 Dec 2026", html);
    }

    [Fact]
    public async Task DefaultRange_IsExactly30Days_OldestDayIn_DayBeforeOut()
    {
        // Today is 15 Dec 2026, so the default 30 days are 16 Nov to 15 Dec, both ends included.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var name = $"Synthetic Patient Boundary {suffix}";
        await TestUsers.CreatePatientAsync(_factory, name, $"RPX{suffix}");

        int facilityId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var patientId = db.Patients.Single(p => p.FullName == name).Id;
            var facility = new Facility { Name = $"Synthetic Boundary Clinic {suffix}", Location = "Test" };
            db.Facilities.Add(facility);
            await db.SaveChangesAsync();
            var practitioner = new Practitioner { FullName = $"Synthetic Practitioner X {suffix}", FacilityId = facility.Id };
            db.Practitioners.Add(practitioner);
            await db.SaveChangesAsync();

            foreach (var day in new[] { new DateOnly(2026, 11, 15), new DateOnly(2026, 11, 16), new DateOnly(2026, 12, 15) })
            {
                var start = day.ToDateTime(new TimeOnly(9, 0));
                db.Appointments.Add(new Appointment { PatientId = patientId, PractitionerId = practitioner.Id,
                    StartTime = start, EndTime = start.AddMinutes(20), Status = AppointmentStatuses.Completed });
            }
            await db.SaveChangesAsync();
            facilityId = facility.Id;
        }

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        // No dates given: the default range is used.
        var html = await client.GetStringAsync(Url(facilityId, "", ""));

        Assert.Matches("id=\"report-from\"[^>]*value=\"2026-11-16\"", html);
        Assert.Matches("id=\"report-to\"[^>]*value=\"2026-12-15\"", html);
        // 16 Nov (oldest day) and 15 Dec (today) count; 15 Nov (the day before) does not.
        Assert.Equal("2", Tile(html, "report-appointments"));
        Assert.Equal("2", Tile(html, "report-attended"));
    }

    [Fact]
    public async Task FromAfterTo_ShowsAMessageNextToFrom_AndNoTiles()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Url(s.FacilityA, "2026-12-10", "2026-12-01"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches("id=\"report-from\"[^>]*aria-describedby=\"report-from-error\"", html);
        Assert.Contains("id=\"report-from-error\"", html);
        Assert.Contains("The From date must be on or before the To date.", html);
        Assert.Contains("id=\"report-refused\"", html);
        Assert.DoesNotContain("id=\"report-appointments\"", html);
        // What was typed stays in the boxes so it can be corrected.
        Assert.Matches("id=\"report-from\"[^>]*value=\"2026-12-10\"", html);
    }

    [Fact]
    public async Task RangeOver366Days_IsRefused_But366DaysIsAllowed()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var tooLong = await client.GetStringAsync(Url(s.FacilityA, "2025-12-14", "2026-12-15"));
        Assert.Contains("id=\"report-to-error\"", tooLong);
        Assert.Contains("Choose a range of 366 days or fewer.", tooLong);
        Assert.DoesNotContain("id=\"report-appointments\"", tooLong);

        var longest = await client.GetStringAsync(Url(s.FacilityA, "2025-12-15", "2026-12-15"));
        Assert.DoesNotContain("id=\"report-to-error\"", longest);
        Assert.Contains("id=\"report-appointments\"", longest);
        Assert.Contains($"{s.FacilityAName}, 15 Dec 2025 to 15 Dec 2026", longest);
    }

    [Fact]
    public async Task UnknownFacility_FallsBackWithANotice()
    {
        await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(Url(999999, "2026-12-01", "2026-12-20"));

        Assert.Contains("That facility was not found, so the first active facility is shown.", html);
        Assert.Contains("id=\"report-appointments\"", html);
    }

    [Fact]
    public async Task FiltersHaveLabels_AndPageHasNoInlineStylesInTheReport()
    {
        await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync("/Manager");
        var section = Regex.Match(html, "<section[^>]*id=\"report\"[\\s\\S]*?</section>").Value;

        Assert.Contains("<form method=\"get\"", section);
        Assert.Contains("<label for=\"report-facility\"", section);
        Assert.Contains("<label for=\"report-from\"", section);
        Assert.Contains("<label for=\"report-to\"", section);
        Assert.DoesNotContain("style=", section);
    }

    // ================= Privacy =================

    [Fact]
    public async Task Report_ShowsNoPatientNamesReasonsOrNotes()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        foreach (var url in new[] { Url(s.FacilityA, "2026-12-01", "2026-12-20"), Url(s.FacilityB, "2026-12-01", "2026-12-20"), "/Manager" })
        {
            var html = await client.GetStringAsync(url);
            foreach (var secret in s.Secrets)
                Assert.DoesNotContain(secret, html);
        }
    }

    // ================= D4-T1: who can open it =================

    [Fact]
    public async Task Manager_CanOpenTheReport()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(Url(s.FacilityA, "2026-12-01", "2026-12-20"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Patient")]
    [InlineData("Admin")]
    public async Task D4T1_OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync("/Manager?facilityId=1&from=2026-12-01&to=2026-12-20");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task D4T1_SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/Manager?facilityId=1&from=2026-12-01&to=2026-12-20");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ================= Helpers =================

    private const string PerformanceUrl = "/Manager/Reports/PractitionerPerformance";

    [Fact]
    public async Task PractitionerPerformance_CountsPatientsAndVisitsAndScopesTheSelection()
    {
        var s = await SeedAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var practitioner = db.Practitioners.Single(p => p.FacilityId == s.FacilityA);
        var other = db.Practitioners.Single(p => p.FacilityId == s.FacilityB);
        var quiet = new Practitioner { FullName = "Synthetic New Practitioner", FacilityId = s.FacilityA };
        db.Practitioners.Add(quiet);
        var patient = db.Appointments.First(a => a.PractitionerId == practitioner.Id).PatientId;
        var noon = ClinicTime.FromUtc(Now);
        foreach (var start in new[] { noon.AddMinutes(-20), noon, noon.AddMinutes(20) })
            db.Appointments.Add(new Appointment { PractitionerId = practitioner.Id, PatientId = patient,
                StartTime = start, EndTime = start.AddMinutes(20), Status = AppointmentStatuses.Scheduled });
        await db.SaveChangesAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var url = $"{PerformanceUrl}?facilityId={s.FacilityA}&from=2026-12-01&to=2026-12-20";
        var html = await client.GetStringAsync(url);
        Assert.Contains("<td>1</td><td>6</td><td>2</td><td>2</td><td>1</td><td>25%</td><td>4</td>", html);
        Assert.Contains("<td>0</td><td>0</td><td>0</td><td>0</td><td>0</td><td>N/A</td><td>0</td>", html);
        foreach (var secret in s.Secrets) Assert.DoesNotContain(secret, html);
        var selected = await client.GetStringAsync($"{url}&practitionerId={quiet.Id}");
        Assert.DoesNotContain("<td>25%</td>", selected);
        Assert.Contains("<td>N/A</td>", selected);
        var mismatch = await client.GetStringAsync($"{url}&practitionerId={other.Id}");
        Assert.Contains("Choose a practitioner at the selected facility", mismatch);
        Assert.DoesNotContain("<tbody>", mismatch);
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [InlineData(null)]
    public async Task PractitionerPerformance_RequiresManager(string? role)
    {
        var before = CountReportViewed();
        var client = role is null ? TestUsers.CreateClient(_factory) : await TestUsers.SignedInClientAsync(_factory, role);
        var response = await client.GetAsync(PerformanceUrl);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(role is null ? "/Identity/Account/Login" : "/Identity/Account/AccessDenied",
            response.Headers.Location!.PathAndQuery);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task PractitionerPerformance_WritesAuditOnSuccess_AndNoneOnMismatchedPractitioner()
    {
        var s = await SeedAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var practitionerName = db.Practitioners.Single(p => p.FacilityId == s.FacilityA).FullName;
        var other = db.Practitioners.Single(p => p.FacilityId == s.FacilityB);

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();

        var ok = await client.GetAsync($"{PerformanceUrl}?facilityId={s.FacilityA}&from=2026-12-01&to=2026-12-20");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(before + 1, CountReportViewed());

        using (var readScope = _factory.Services.CreateScope())
        {
            var readDb = readScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var summary = readDb.AuditEntries
                .Where(a => a.Action == AuditAction.ManagerReportViewed)
                .OrderByDescending(a => a.Id)
                .Select(a => a.Summary)
                .First();
            Assert.Contains($"facility {s.FacilityA}", summary);
            Assert.Contains("2026-12-01 to 2026-12-20", summary);
            foreach (var secret in s.Secrets) Assert.DoesNotContain(secret, summary);
            Assert.DoesNotContain(practitionerName, summary);
        }

        var mismatch = await client.GetAsync($"{PerformanceUrl}?facilityId={s.FacilityA}&from=2026-12-01&to=2026-12-20&practitionerId={other.Id}");
        Assert.Equal(HttpStatusCode.OK, mismatch.StatusCode);
        Assert.Equal(before + 1, CountReportViewed());
    }

    [Theory]
    [InlineData("2026-12-20", "2026-12-01", "The From date must be on or before the To date.")]
    [InlineData("2025-12-19", "2026-12-20", "Choose a range of 366 days or fewer.")]
    public async Task PractitionerPerformance_InvalidRanges_ShowMessageNoTable_AndWriteNoAudit(
        string from, string to, string expectedMessage)
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountReportViewed();

        var html = await client.GetStringAsync($"{PerformanceUrl}?facilityId={s.FacilityA}&from={from}&to={to}");

        Assert.Contains(expectedMessage, html);
        Assert.DoesNotContain("<table", html);
        Assert.DoesNotContain("<tbody>", html);
        Assert.Equal(before, CountReportViewed());
    }

    [Fact]
    public async Task PractitionerPerformance_CountsInactivePractitionersPastAppointments()
    {
        var s = await SeedAsync();
        Practitioner inactive;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var active = db.Practitioners.Single(p => p.FacilityId == s.FacilityA);
            var patientId = db.Appointments.First(a => a.PractitionerId == active.Id).PatientId;
            inactive = new Practitioner
            {
                FullName = $"Synthetic Inactive Practitioner {Guid.NewGuid():N}",
                FacilityId = s.FacilityA,
                IsActive = false
            };
            db.Practitioners.Add(inactive);
            await db.SaveChangesAsync();

            var day5 = new DateTime(2026, 12, 5, 9, 0, 0);
            var day6 = new DateTime(2026, 12, 6, 9, 0, 0);
            db.Appointments.AddRange(
                new Appointment { PractitionerId = inactive.Id, PatientId = patientId, StartTime = day5, EndTime = day5.AddMinutes(20), Status = AppointmentStatuses.Completed },
                new Appointment { PractitionerId = inactive.Id, PatientId = patientId, StartTime = day6, EndTime = day6.AddMinutes(20), Status = AppointmentStatuses.Missed });
            await db.SaveChangesAsync();
        }

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var url = $"{PerformanceUrl}?facilityId={s.FacilityA}&from=2026-12-01&to=2026-12-20";
        var html = await client.GetStringAsync(url);

        Assert.Contains($"{inactive.FullName} (inactive)", html);
        Assert.Contains($"<th scope=\"row\">{inactive.FullName}</th><td>1</td><td>1</td><td>1</td><td>0</td><td>0</td><td>50%</td><td>0</td>", html);

        var filtered = await client.GetStringAsync($"{url}&practitionerId={inactive.Id}");
        Assert.Contains($"<th scope=\"row\">{inactive.FullName}</th><td>1</td><td>1</td><td>1</td><td>0</td><td>0</td><td>50%</td><td>0</td>", filtered);
    }

    private int CountReportViewed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditAction.ManagerReportViewed);
    }

    private static string Url(int facilityId, string from, string to) =>
        $"/Manager?facilityId={facilityId}&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}";

    private static string Tile(string html, string id)
    {
        var m = Regex.Match(html, $"id=\"{id}\">([^<]*)<");
        Assert.True(m.Success, $"Tile {id} not found.");
        return WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
    }

    private sealed record Seeded(int FacilityA, string FacilityAName, int FacilityB, IReadOnlyList<string> Secrets);

    // Facility A, 1-20 Dec 2026 (today is 15 Dec):
    //   10 appointments on days 1-10: days 1-6 attended, 7-8 did not attend, 9-10 cancelled;
    //   plus 30 Nov and 21 Dec (outside the range).
    //   Pending requests wanted on 2, 8 and 16 Dec (oldest sent 2 days 3 hours ago);
    //   plus one for 22 Dec (outside) and a confirmed one (not pending).
    //   Open follow-ups due 10 Dec (overdue) and 18 Dec; a booked one; one due 25 Dec (outside).
    // Facility B (same range): 3 did-not-attend appointments, 1 pending request, 1 open follow-up.
    // Plus an inactive facility, so the dropdown order can be checked.
    private async Task<Seeded> SeedAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var nameA = $"Synthetic Patient Alpha {suffix}";
        var nameB = $"Synthetic Patient Beta {suffix}";
        await TestUsers.CreatePatientAsync(_factory, nameA, $"RPA{suffix}");
        await TestUsers.CreatePatientAsync(_factory, nameB, $"RPB{suffix}");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patientA = db.Patients.Single(p => p.FullName == nameA).Id;
        var patientB = db.Patients.Single(p => p.FullName == nameB).Id;

        var facilityA = new Facility { Name = $"Synthetic Report Clinic A {suffix}", Location = "Test" };
        var facilityB = new Facility { Name = $"Synthetic Report Clinic B {suffix}", Location = "Test" };
        var inactive = new Facility { Name = $"Synthetic Closed Clinic {suffix}", Location = "Test", IsActive = false };
        db.Facilities.AddRange(facilityA, facilityB, inactive);
        await db.SaveChangesAsync();

        var practitionerA = new Practitioner { FullName = $"Synthetic Practitioner A {suffix}", FacilityId = facilityA.Id };
        var practitionerB = new Practitioner { FullName = $"Synthetic Practitioner B {suffix}", FacilityId = facilityB.Id };
        db.Practitioners.AddRange(practitionerA, practitionerB);
        await db.SaveChangesAsync();

        Appointment Appt(Practitioner p, int patientId, DateOnly day, string status)
        {
            var start = day.ToDateTime(new TimeOnly(9, 0));
            var a = new Appointment { PatientId = patientId, PractitionerId = p.Id, StartTime = start,
                EndTime = start.AddMinutes(20), Status = status };
            db.Appointments.Add(a);
            return a;
        }

        string[] statusesByDay =
        [
            AppointmentStatuses.Completed, AppointmentStatuses.Completed, AppointmentStatuses.Completed,
            AppointmentStatuses.Completed, AppointmentStatuses.Completed, AppointmentStatuses.Completed,
            AppointmentStatuses.Missed, AppointmentStatuses.Missed,
            AppointmentStatuses.Cancelled, AppointmentStatuses.Cancelled
        ];
        var inRange = statusesByDay.Select((status, i) => Appt(practitionerA, patientA, Dec1.AddDays(i), status)).ToList();
        Appt(practitionerA, patientA, new DateOnly(2026, 11, 30), AppointmentStatuses.Completed);
        Appt(practitionerA, patientA, new DateOnly(2026, 12, 21), AppointmentStatuses.Missed);
        var atB = Enumerable.Range(0, 3)
            .Select(i => Appt(practitionerB, patientB, Dec1.AddDays(i), AppointmentStatuses.Missed)).ToList();
        await db.SaveChangesAsync();

        var reasons = new List<string>();
        void Request(int facilityId, int patientId, DateOnly wanted, DateTime sent,
            string status = AppointmentRequestStatuses.Pending)
        {
            var reason = $"Synthetic secret reason {reasons.Count} {suffix}";
            reasons.Add(reason);
            db.AppointmentRequests.Add(new AppointmentRequest
            {
                PatientId = patientId, FacilityId = facilityId, TargetDate = wanted, CreatedAt = sent,
                TrackingReference = $"MCT-RPT-{Guid.NewGuid():N}"[..20], Reason = reason, Status = status
            });
        }

        Request(facilityA.Id, patientA, new DateOnly(2026, 12, 2), Now.AddDays(-2).AddHours(-3));
        Request(facilityA.Id, patientA, new DateOnly(2026, 12, 8), Now.AddHours(-5));
        Request(facilityA.Id, patientA, new DateOnly(2026, 12, 16), Now.AddHours(-1));
        Request(facilityA.Id, patientA, new DateOnly(2026, 12, 22), Now.AddDays(-9));
        Request(facilityA.Id, patientA, new DateOnly(2026, 12, 3), Now.AddDays(-8), AppointmentRequestStatuses.Confirmed);
        Request(facilityB.Id, patientB, new DateOnly(2026, 12, 4), Now.AddDays(-1));

        var notes = new List<string>();
        void FollowUp(Appointment appointment, DateOnly dueBy, string status = FollowUpStatuses.Open)
        {
            var note = $"Synthetic secret note {notes.Count} {suffix}";
            notes.Add(note);
            db.FollowUps.Add(new FollowUp
            {
                AppointmentId = appointment.Id, DueBy = dueBy, Status = status, Note = note,
                CreatedByUserId = "synthetic-report-clinician"
            });
        }

        FollowUp(inRange[0], new DateOnly(2026, 12, 10));
        FollowUp(inRange[1], new DateOnly(2026, 12, 18));
        FollowUp(inRange[2], new DateOnly(2026, 12, 12), FollowUpStatuses.Booked);
        FollowUp(inRange[3], new DateOnly(2026, 12, 25));
        FollowUp(atB[0], new DateOnly(2026, 12, 12));
        await db.SaveChangesAsync();

        return new Seeded(facilityA.Id, facilityA.Name, facilityB.Id,
            [nameA, nameB, $"RPA{suffix}", $"RPB{suffix}", .. reasons, .. notes]);
    }
}
