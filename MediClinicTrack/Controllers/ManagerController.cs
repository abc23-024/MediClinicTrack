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
    private readonly ManagerReportDetailsService _details;
    private readonly AuditService _audit;

    public ManagerController(
        StaffDashboardService dashboards,
        ManagerReportPageService reports,
        ManagerReportDetailsService details,
        AuditService audit)
    {
        _dashboards = dashboards;
        _reports = reports;
        _details = details;
        _audit = audit;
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

    private static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}