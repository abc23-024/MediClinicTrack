using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// "Export CSV" for the three aggregate Manager reports. The clock is fixed at
// 15 Dec 2026, 12:00 clinic time (ManagerReportAppFactory). Synthetic data only.
public class ReportCsvExportTests : IClassFixture<ManagerReportAppFactory>
{
    private const string DashboardUrl = "/Manager";
    private const string OutcomesUrl = "/Manager/Reports/AppointmentOutcomes";
    private const string PerformanceUrl = "/Manager/Reports/PractitionerPerformance";
    private const string From = "2026-12-01";
    private const string To = "2026-12-15";

    private readonly ManagerReportAppFactory _factory;

    public ReportCsvExportTests(ManagerReportAppFactory factory) => _factory = factory;

    // ================= Who may download =================

    [Theory]
    [InlineData(DashboardUrl, "manager-dashboard")]
    [InlineData(OutcomesUrl, "appointment-outcomes")]
    [InlineData(PerformanceUrl, "practitioner-performance")]
    public async Task Manager_GetsCsvFile_WithBomAttachmentAndNoStore(string pageUrl, string slug)
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync(ExportUrl(pageUrl, s.FacilityId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType.CharSet);
        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal($"{slug}_{s.FacilityId}_{From}_{To}.csv", disposition.FileName!.Trim('"'));
        Assert.True(response.Headers.CacheControl!.NoStore);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 3);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);

        var rows = Parse(bytes);
        Assert.Equal(new[] {"Facility", s.FacilityName}, rows[1]);
        Assert.Contains(rows, r => r.SequenceEqual(new[] { "From", From }));
        Assert.Contains(rows, r => r.SequenceEqual(new[] { "To", To }));
        Assert.Contains(rows, r => r.SequenceEqual(new[] { "Generated at (clinic time)", "2026-12-15 12:00" }));
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Receptionist")]
    [InlineData("Admin")]
    [InlineData(null)]
    public async Task OtherRolesAreRefused_AndSignedOutUsersGoToLogin(string? role)
    {
        var s = await SeedAsync();
        var client = role is null ? TestUsers.CreateClient(_factory) : await TestUsers.SignedInClientAsync(_factory, role);
        var before = CountExported();

        foreach (var page in new[] { DashboardUrl, OutcomesUrl, PerformanceUrl })
        {
            var response = await client.GetAsync(ExportUrl(page, s.FacilityId));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith(role is null ? "/Identity/Account/Login" : "/Identity/Account/AccessDenied",
                response.Headers.Location!.PathAndQuery);
        }

        Assert.Equal(before, CountExported());
    }

    // ================= Same numbers as the page =================

    [Fact]
    public async Task OutcomesCsv_EqualsThePageTiles()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var query = $"?facilityId={s.FacilityId}&from={From}&to={To}";

        var html = await client.GetStringAsync(OutcomesUrl + query);
        var rows = Parse(await client.GetByteArrayAsync(OutcomesUrl + "/Export" + query));

        var expected = new Dictionary<string, string>
        {
            ["Total appointments"] = Tile(html, "outcomes-total"),
            ["Completed consultations"] = Tile(html, "outcomes-completed"),
            ["Did not attend"] = Tile(html, "outcomes-missed"),
            ["Cancelled"] = Tile(html, "outcomes-cancelled"),
            ["Awaiting outcome"] = Tile(html, "outcomes-awaiting"),
            ["No-show rate"] = Tile(html, "outcomes-no-show")
        };
        Assert.Equal(new[] {"Measure", "Value", "Notes"}, DataRows(rows)[0]);
        Assert.Equal(expected, DataRows(rows).Skip(1).ToDictionary(r => r[0], r => r[1]));

        // The known dataset, so a wrong page would not pass by accident.
        Assert.Equal("5", expected["Total appointments"]);
        Assert.Equal("33.3%", expected["No-show rate"]);
    }

    [Fact]
    public async Task OutcomesCsv_ForOnePractitioner_EqualsThePage()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var query = $"?facilityId={s.FacilityId}&from={From}&to={To}&practitionerId={s.QuietPractitionerId}";

        var html = await client.GetStringAsync(OutcomesUrl + query);
        var rows = Parse(await client.GetByteArrayAsync(OutcomesUrl + "/Export" + query));

        Assert.Equal(Tile(html, "outcomes-total"), Value(rows, "Total appointments"));
        Assert.Equal("0", Value(rows, "Total appointments"));
        Assert.Equal(Tile(html, "outcomes-no-show"), Value(rows, "No-show rate"));
        Assert.Contains(rows, r => r.SequenceEqual(new[] { "Practitioner", s.QuietPractitionerName }));
    }

    [Fact]
    public async Task PerformanceCsv_HasOneRowPerPractitioner_EqualToTheTable()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var query = $"?facilityId={s.FacilityId}&from={From}&to={To}";

        var html = await client.GetStringAsync(PerformanceUrl + query);
        var rows = Parse(await client.GetByteArrayAsync(PerformanceUrl + "/Export" + query));

        var table = Regex.Matches(html, "<tr><th scope=\"row\">(.*?)</th>((?:<td>.*?</td>)+)</tr>")
            .Select(m => new[] { WebUtility.HtmlDecode(m.Groups[1].Value) }
                .Concat(Regex.Matches(m.Groups[2].Value, "<td>(.*?)</td>").Select(c => WebUtility.HtmlDecode(c.Groups[1].Value)))
                .ToArray())
            .ToList();

        var data = DataRows(rows);
        Assert.Equal(new[] {"Practitioner", "Patients assisted", "Completed consultations", "Did not attend",
            "Cancelled", "Awaiting outcome", "No-show rate", "Follow-ups requested"}, data[0]);
        Assert.Equal(2, table.Count);
        Assert.Equal(table, data.Skip(1).ToList());

        var busy = data.Single(r => r[0] == s.BusyPractitionerName);
        Assert.Equal(new[] {"1", "2", "1", "1", "1", "33.3%", "1"}, busy[1..]);
        var quiet = data.Single(r => r[0] == s.QuietPractitionerName);
        Assert.Equal("N/A", quiet[6]);
    }

    [Fact]
    public async Task DashboardCsv_EqualsTheDashboardTiles()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var query = $"?facilityId={s.FacilityId}&from={From}&to={To}";

        var html = await client.GetStringAsync(DashboardUrl + query);
        var rows = Parse(await client.GetByteArrayAsync(DashboardUrl + "/Export" + query));

        var ids = new Dictionary<string, string>
        {
            ["Appointments"] = "report-appointments",
            ["Attended"] = "report-attended",
            ["Did not attend"] = "report-did-not-attend",
            ["Cancelled"] = "report-cancelled",
            ["No-show rate"] = "report-no-show-rate",
            ["Pending requests"] = "report-pending",
            ["Oldest wait"] = "report-oldest-wait",
            ["Open follow-ups"] = "report-open-followups",
            ["Overdue follow-ups"] = "report-overdue-followups"
        };
        var data = DataRows(rows);
        Assert.Equal(ids.Count, data.Count - 1);
        foreach (var (label, id) in ids)
            Assert.Equal(Tile(html, id), Value(rows, label));
        Assert.Equal("5", Value(rows, "Appointments"));
    }

    // ================= Quoting and formula injection =================

    [Fact]
    public async Task QuotesAndCommasInANameRoundTrip()
    {
        var s = await SeedAsync();
        var name = "Dr \"Neo\", Sebina";
        AddPractitioner(s.FacilityId, name);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var bytes = await client.GetByteArrayAsync($"{PerformanceUrl}/Export?facilityId={s.FacilityId}&from={From}&to={To}");

        Assert.Contains("\"Dr \"\"Neo\"\", Sebina\",0,", Encoding.UTF8.GetString(bytes));
        Assert.Contains(DataRows(Parse(bytes)), r => r[0] == name && r.Length == 8);
    }

    [Fact]
    public async Task CellsThatLookLikeFormulas_GetASingleQuoteInFront()
    {
        var s = await SeedAsync();
        var names = new[] { "=HYPERLINK(\"x\")", "+Synthetic Plus", "-Synthetic Minus", "@Synthetic At" };
        foreach (var n in names) AddPractitioner(s.FacilityId, n);
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var data = DataRows(Parse(await client.GetByteArrayAsync(
            $"{PerformanceUrl}/Export?facilityId={s.FacilityId}&from={From}&to={To}")));

        foreach (var n in names)
        {
            Assert.Contains(data, r => r[0] == "'" + n);
            Assert.DoesNotContain(data, r => r[0] == n);
        }
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tcmd", "'\tcmd")]
    [InlineData("\rcmd", "\"'\rcmd\"")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("33.3%", "33.3%")]
    [InlineData("", "")]
    public void CsvWriterCell_GuardsAndQuotes(string input, string expected) =>
        Assert.Equal(expected, CsvWriter.Cell(input));

    // ================= Invalid filters: no file, no audit row =================

    [Theory]
    [InlineData(DashboardUrl, "from=2026-12-15&to=2026-12-01")]      // reversed
    [InlineData(OutcomesUrl, "from=2026-12-15&to=2026-12-01")]
    [InlineData(PerformanceUrl, "from=2026-12-15&to=2026-12-01")]
    [InlineData(DashboardUrl, "from=2025-01-01&to=2026-12-15")]      // over 366 days
    [InlineData(OutcomesUrl, "from=2025-01-01&to=2026-12-15")]
    [InlineData(PerformanceUrl, "from=2025-01-01&to=2026-12-15")]
    public async Task BadRange_RedirectsBackWithTheSameQuery_NoFileNoAudit(string pageUrl, string dates)
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountExported();
        var query = $"?facilityId={s.FacilityId}&{dates}";

        var response = await client.GetAsync(pageUrl + "/Export" + query);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(pageUrl + query, response.Headers.Location!.OriginalString);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal(before, CountExported());

        // The page itself shows its normal error and no Export button.
        var html = await client.GetStringAsync(response.Headers.Location!.OriginalString);
        Assert.Contains(pageUrl == PerformanceUrl ? "role=\"alert\"" : "class=\"report-error\"", html);
        Assert.DoesNotContain("Export CSV", html);
    }

    [Theory]
    [InlineData(OutcomesUrl)]
    [InlineData(PerformanceUrl)]
    public async Task PractitionerFromAnotherFacility_RedirectsBack_NoFileNoAudit(string pageUrl)
    {
        var s = await SeedAsync();
        var other = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var before = CountExported();
        var query = $"?facilityId={s.FacilityId}&from={From}&to={To}&practitionerId={other.BusyPractitionerId}";

        var response = await client.GetAsync(pageUrl + "/Export" + query);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(pageUrl + query, response.Headers.Location!.OriginalString);
        Assert.Equal(before, CountExported());
    }

    [Theory]
    [InlineData(DashboardUrl)]
    [InlineData(OutcomesUrl)]
    [InlineData(PerformanceUrl)]
    public async Task UnknownFacility_RedirectsBack_NoFileNoAudit(string pageUrl)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await SeedAsync();
        var before = CountExported();

        var response = await client.GetAsync($"{pageUrl}/Export?facilityId=987654&from={From}&to={To}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(pageUrl + "?facilityId=987654", response.Headers.Location!.OriginalString);
        Assert.Equal(before, CountExported());
    }

    // ================= Audit and privacy =================

    [Fact]
    public async Task EachExport_WritesExactlyOneAuditRow_WithIdsAndDatesOnly()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var cases = new[]
        {
            (DashboardUrl, $"Exported manager-dashboard for facility {s.FacilityId}, {From} to {To}"),
            (OutcomesUrl, $"Exported appointment-outcomes for facility {s.FacilityId}, {From} to {To}"),
            (PerformanceUrl, $"Exported practitioner-performance for facility {s.FacilityId}, {From} to {To}")
        };
        foreach (var (page, summary) in cases)
        {
            var before = CountExported();
            var response = await client.GetAsync(ExportUrl(page, s.FacilityId));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(before + 1, CountExported());

            var entry = LatestExported();
            Assert.Equal(summary, entry.Summary);
            Assert.Null(entry.TargetUserId);
            Assert.Equal("Manager report exported", AuditService.Label(entry.Action));
        }

        // With a practitioner: the id only, never the name.
        await client.GetAsync($"{PerformanceUrl}/Export?facilityId={s.FacilityId}&from={From}&to={To}&practitionerId={s.BusyPractitionerId}");
        var withPractitioner = LatestExported();
        Assert.Equal($"Exported practitioner-performance for facility {s.FacilityId}, practitioner {s.BusyPractitionerId}, {From} to {To}",
            withPractitioner.Summary);
        foreach (var name in new[] { s.FacilityName, s.BusyPractitionerName, s.PatientName })
            Assert.DoesNotContain(name, withPractitioner.Summary);

        // An export is not also logged as a page view.
        var viewed = CountViewed();
        await client.GetAsync(ExportUrl(OutcomesUrl, s.FacilityId));
        Assert.Equal(viewed, CountViewed());
    }

    [Fact]
    public async Task NoExport_ContainsPatientNamesIdNumbersOrNotes()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        foreach (var page in new[] { DashboardUrl, OutcomesUrl, PerformanceUrl })
        {
            var text = Encoding.UTF8.GetString(await client.GetByteArrayAsync(ExportUrl(page, s.FacilityId)));
            foreach (var secret in s.Secrets)
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@example.test", text);
        }
    }

    [Fact]
    public async Task ExportButton_IsShown_WithTheCurrentFilters()
    {
        var s = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var outcomes = await client.GetStringAsync(
            $"{OutcomesUrl}?facilityId={s.FacilityId}&from={From}&to={To}&practitionerId={s.BusyPractitionerId}");
        Assert.Contains($"href=\"/Manager/Reports/AppointmentOutcomes/Export?facilityId={s.FacilityId}&amp;from={From}&amp;to={To}&amp;practitionerId={s.BusyPractitionerId}\"", outcomes);

        var performance = await client.GetStringAsync($"{PerformanceUrl}?facilityId={s.FacilityId}&from={From}&to={To}");
        Assert.Contains($"href=\"/Manager/Reports/PractitionerPerformance/Export?facilityId={s.FacilityId}&amp;from={From}&amp;to={To}\"", performance);

        var dashboard = await client.GetStringAsync($"{DashboardUrl}?facilityId={s.FacilityId}&from={From}&to={To}");
        Assert.Contains($"href=\"/Manager/Export?facilityId={s.FacilityId}&amp;from={From}&amp;to={To}\"", dashboard);
    }

    // ================= MySQL =================

    // MySQL only: runs when MCT_TEST_MYSQL holds a server connection string, skipped otherwise.
    [MySqlFact]
    public async Task PerformanceExport_EqualsThePage_OnMySql()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection)).Options;
        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            var facility = new Facility { Name = "Synthetic export clinic", Location = "Test" };
            var busy = new Practitioner { FullName = "Dr \"Neo\", Synthetic", Facility = facility };
            var quiet = new Practitioner { FullName = "=Synthetic Quiet", Facility = facility };
            var patient = new Patient { FullName = "Synthetic Export Patient", IdType = "Passport", IdNumber = "EXPORT1234",
                ApplicationUser = new ApplicationUser { UserName = "synthetic-export-patient" }, DateOfBirth = new DateOnly(1990, 1, 1) };
            var statuses = new[] { AppointmentStatuses.Completed, AppointmentStatuses.Completed, AppointmentStatuses.Missed,
                AppointmentStatuses.Cancelled, AppointmentStatuses.Scheduled };
            for (var i = 0; i < statuses.Length; i++)
            {
                var start = new DateTime(2026, 12, 1, 9 + i, 0, 0);
                db.Appointments.Add(new Appointment { Patient = patient, Practitioner = busy,
                    StartTime = start, EndTime = start.AddMinutes(20), Status = statuses[i] });
            }
            db.Practitioners.Add(quiet);
            await db.SaveChangesAsync();

            var clock = new ClinicTime(TimeProvider.System);
            var filters = new ManagerReportPageService(db, clock, new ManagerReportService(db, clock));
            var performance = new PractitionerPerformanceService(db, clock, filters);
            var exports = new ReportCsvExportService(clock, filters,
                new AppointmentOutcomesReportService(db, clock), performance);

            var page = await performance.GetAsync(facility.Id, null, "2026-12-01", "2026-12-01", default);
            var file = await exports.PractitionerPerformanceAsync(facility.Id, null, "2026-12-01", "2026-12-01");

            Assert.NotNull(file);
            var data = DataRows(Parse(file.Content)).Skip(1).ToList();
            Assert.Equal(page.Rows.Count, data.Count);
            foreach (var row in page.Rows)
            {
                var csvName = row.Name.StartsWith('=') ? "'" + row.Name : row.Name;
                var csv = data.Single(r => r[0] == csvName);
                Assert.Equal(new[] { row.Patients, row.Completed, row.Missed, row.Cancelled, row.Awaiting, row.FollowUps }
                        .Select(n => n.ToString()).Append(row.NoShowRate),
                    new[] { csv[1], csv[2], csv[3], csv[4], csv[5], csv[7], csv[6] });
            }
            Assert.Equal(new[] {"1", "2", "1", "1", "1", "33.3%", "0"}, data.Single(r => r[0] == busy.FullName)[1..]);
            Assert.DoesNotContain(patient.FullName, Encoding.UTF8.GetString(file.Content));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    // ================= Helpers =================

    private static string ExportUrl(string pageUrl, int facilityId) =>
        $"{pageUrl}/Export?facilityId={facilityId}&from={From}&to={To}";

    private static string Tile(string html, string id)
    {
        var match = Regex.Match(html, $"id=\"{id}\">([^<]*)<");
        Assert.True(match.Success, $"Tile {id} not found.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    // The rows after the header block's blank line.
    private static List<string[]> DataRows(List<string[]> rows)
    {
        var blank = rows.FindIndex(r => r.Length == 1 && r[0] == "");
        Assert.True(blank > 0, "No blank line after the header block.");
        return rows.Skip(blank + 1).ToList();
    }

    private static string Value(List<string[]> rows, string label) => DataRows(rows).Single(r => r[0] == label)[1];

    // A small RFC 4180 reader, so the tests check what a spreadsheet would actually read.
    private static List<string[]> Parse(byte[] bytes)
    {
        var text = new UTF8Encoding(false).GetString(bytes);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];

        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                row.Add(cell.ToString()); cell.Clear();
                rows.Add([.. row]); row.Clear();
                i++;
            }
            else cell.Append(c);
        }
        Assert.Empty(row);
        Assert.Equal(0, cell.Length);
        return rows;
    }

    private int CountExported()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditAction.ManagerReportExported);
    }

    private int CountViewed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditAction.ManagerReportViewed);
    }

    private AuditEntry LatestExported()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AuditEntries.Where(a => a.Action == AuditAction.ManagerReportExported)
            .OrderByDescending(a => a.Id).First();
    }

    private void AddPractitioner(int facilityId, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Practitioners.Add(new Practitioner { FullName = name, Specialty = "General", FacilityId = facilityId });
        db.SaveChanges();
    }

    private sealed record Seeded(int FacilityId, string FacilityName,
        int BusyPractitionerId, string BusyPractitionerName,
        int QuietPractitionerId, string QuietPractitionerName,
        string PatientName, IReadOnlyList<string> Secrets);

    // One facility with two practitioners. The busy one, between 1 and 15 Dec 2026:
    // 2 completed, 1 did not attend, 1 cancelled, 1 still Scheduled in the past (awaiting),
    // and one follow-up. The quiet one has nothing. One patient, with a name, ID number,
    // cancellation reason and follow-up note that must never reach a file.
    private async Task<Seeded> SeedAsync()
    {
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var patientName = $"Synthetic Export Patient {tag}";
        var idNumber = $"EXP{tag}";
        var reason = $"Synthetic cancel reason {tag}";
        var note = $"Synthetic follow-up note {tag}";
        var email = await TestUsers.CreatePatientAsync(_factory, patientName, idNumber);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patientId = db.Patients.Single(p => p.IdNumber == idNumber).Id;

        var facility = new Facility { Name = $"Synthetic Export Clinic {tag}", Location = "Test Location" };
        var busy = new Practitioner { FullName = $"Synthetic Busy Practitioner {tag}", Specialty = "General", Facility = facility };
        var quiet = new Practitioner { FullName = $"Synthetic Quiet Practitioner {tag}", Specialty = "General", Facility = facility };
        db.AddRange(facility, busy, quiet);
        await db.SaveChangesAsync();

        Appointment Add(int day, int hour, string status, string? cancelReason = null)
        {
            var start = new DateTime(2026, 12, day, hour, 0, 0);
            var appointment = new Appointment
            {
                PatientId = patientId, PractitionerId = busy.Id, StartTime = start, EndTime = start.AddMinutes(20),
                Status = status, CancellationReason = cancelReason
            };
            db.Appointments.Add(appointment);
            return appointment;
        }

        var attended = Add(2, 9, AppointmentStatuses.Completed);
        Add(3, 9, AppointmentStatuses.Completed);
        Add(4, 9, AppointmentStatuses.Missed);
        Add(5, 9, AppointmentStatuses.Cancelled, reason);
        Add(10, 9, AppointmentStatuses.Scheduled);
        await db.SaveChangesAsync();

        db.FollowUps.Add(new FollowUp
        {
            AppointmentId = attended.Id, DueBy = new DateOnly(2026, 12, 20), Status = FollowUpStatuses.Open,
            Note = note, CreatedByUserId = "synthetic-export-clinician"
        });
        await db.SaveChangesAsync();

        return new Seeded(facility.Id, facility.Name, busy.Id, busy.FullName, quiet.Id, quiet.FullName,
            patientName, [patientName, idNumber, reason, note, email]);
    }
}
