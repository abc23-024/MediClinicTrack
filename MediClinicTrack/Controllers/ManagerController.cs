using System.Globalization;
using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Manager area. The role check runs on the server for every action here:
// other roles get Access denied, signed-out users are sent to the login page.
[Authorize(Roles = "Manager")]
public class ManagerController : Controller
{
    private readonly StaffDashboardService _dashboards;
    private readonly ManagerReportPageService _reports;
    private readonly AppointmentOutcomesReportService _outcomes;
    private readonly ManagerReportDetailsService _details;
    private readonly AuditService _audit;
    private readonly ReportCsvExportService _exports;

    public ManagerController(
        StaffDashboardService dashboards,
        ManagerReportPageService reports,
        AppointmentOutcomesReportService outcomes,
        ManagerReportDetailsService details,
        AuditService audit,
        ReportCsvExportService exports)
    {
        _dashboards = dashboards;
        _reports = reports;
        _outcomes = outcomes;
        _details = details;
        _audit = audit;
        _exports = exports;
    }

    // GET /Manager?facilityId=1&from=2026-11-15&to=2026-12-15
    // A GET form, so a filtered report can be bookmarked. Totals only, so no audit entry:
    // no patient record is changed or revealed.
    public async Task<IActionResult> Index(int? facilityId, string? from, string? to, CancellationToken cancellationToken)
    {
        var model = await _dashboards.GetManagerAsync();
        model.Report = await _reports.GetAsync(facilityId, from, to, cancellationToken);
        return View(model);
    }

    // GET /Manager/Export?facilityId=1&from=2026-11-15&to=2026-12-15
    // The dashboard's report tiles as a CSV file. Same filters and numbers as the page.
    // Filters the page would warn about (bad range, unknown facility, unreadable date):
    // no file and no audit row; the user is sent back to the page, which shows the message.
    [HttpGet("/Manager/Export")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Export(int? facilityId, string? from, string? to, CancellationToken cancellationToken)
    {
        var file = ModelState.IsValid ? await _exports.DashboardAsync(facilityId, from, to, cancellationToken) : null;
        return await CsvOrBackAsync(file, "/Manager");
    }

    // GET /Manager/Reports/AppointmentOutcomes/Export?facilityId=1&from=...&to=...&practitionerId=2
    // The appointment outcomes report as a CSV file. Same rules as Export above.
    [HttpGet("/Manager/Reports/AppointmentOutcomes/Export")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> AppointmentOutcomesExport(
        int? facilityId, string? from, string? to, int? practitionerId,
        CancellationToken cancellationToken)
    {
        var file = ModelState.IsValid
            ? await _exports.AppointmentOutcomesAsync(facilityId, from, to, practitionerId, cancellationToken)
            : null;
        return await CsvOrBackAsync(file, "/Manager/Reports/AppointmentOutcomes");
    }

    [HttpGet("/Manager/Reports/FollowUps")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> FollowUps(int? facilityId, string? from, string? to, int? practitionerId,
        [FromServices] FollowUpReportService followUps, [FromServices] ReportFilterService reportFilters,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest();
        var filters = await reportFilters.BuildAsync(facilityId, from, to, practitionerId,
            Url.Content("~/Manager/Reports/FollowUps"), showPractitioner: true, cancellationToken);
        IReadOnlyList<FollowUpReportRow> rows = [];
        if (filters.CanReport && filters.FacilityId is int id)
        {
            var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (actorId is null) return Forbid();
            rows = await followUps.GetAsync(id, filters.From, filters.To, filters.PractitionerId, cancellationToken);
            await _audit.RecordAsync(actorId, AuditAction.ManagerReportViewed, null, "Viewed follow-up performance report");
        }
        return View(new FollowUpReportViewModel(filters, rows));
    }

    // GET /Manager/Reports/AppointmentOutcomes?facilityId=1&from=2026-11-15&to=2026-12-15&practitionerId=2
    // Task B3: appointment outcomes report. Totals only — no patient-identifiable fields.
    [HttpGet("/Manager/Reports/AppointmentOutcomes")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> AppointmentOutcomes(
        int? facilityId, string? from, string? to, int? practitionerId,
        CancellationToken cancellationToken)
    {
        var model = await _outcomes.GetAsync(facilityId, from, to, practitionerId, cancellationToken);

        // Audit: one ManagerReportViewed row per successful page load.
        // Summary: report name + facility + dates only — no names.
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null && model.Tiles is not null)
        {
            var practitioner = model.PractitionerId is int pid ? $", practitioner {pid}" : "";
            await _audit.RecordAsync(actorId, AuditAction.ManagerReportViewed, null,
                $"Viewed Appointment outcomes report (facility {model.FacilityId}, " +
                $"{model.FromText} to {model.ToText}{practitioner})");
        }

        // The view lives in Views/Manager/Reports/, so name it explicitly.
        return View("Reports/AppointmentOutcomes", model);
    }

    // GET /Manager/ReportDetails?facilityId=1&from=2026-11-15&to=2026-12-15&reportType=attended&page=1
    // D3: the list behind a dashboard tile. It shows patient names, so each page load is
    // audited once. The summary holds only the list and the filters, never a name or reason.
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ReportDetails(
        int? facilityId, string? from, string? to, string? reportType, int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (facilityId is not int facility || !TryDate(from, out var fromDate) || !TryDate(to, out var toDate))
        {
            return View(new ReportDetailsViewModel
            {
                Error = "The facility or dates in this link are not valid. Go back to the dashboard and choose them again."
            });
        }

        // The same range rule as the dashboard: From not after To, and at most 366 days.
        var (fromError, toError) = ManagerReportPageService.CheckRange(fromDate, toDate);
        if (fromError is not null || toError is not null)
        {
            return View(new ReportDetailsViewModel
            {
                Error = $"{fromError ?? toError} Go back to the dashboard and choose the dates again."
            });
        }

        var model = await _details.GetAsync(reportType, facility, fromDate, toDate, page, cancellationToken);
        if (model is null)
            return NotFound();

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
        {
            await _audit.RecordAsync(actorId, AuditAction.ManagerReportViewed, null,
                $"Viewed manager report list '{reportType}' for facility {facility}, {fromDate:yyyy-MM-dd} to {toDate:yyyy-MM-dd}");
        }

        return View(model);
    }

    // A good file: one ManagerReportExported audit row, then the download.
    // No file: back to the report page with the same query, so it shows its usual message.
    private async Task<IActionResult> CsvOrBackAsync(ReportCsvFile? file, string pagePath)
    {
        if (file is null)
            return LocalRedirect(pagePath + Request.QueryString);

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
            await _audit.RecordAsync(actorId, AuditAction.ManagerReportExported, null, file.AuditSummary);

        return File(file.Content, "text/csv; charset=utf-8", file.FileName);
    }

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}