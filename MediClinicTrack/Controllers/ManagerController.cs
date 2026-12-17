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
    private readonly AuditService _audit;

    public ManagerController(
        StaffDashboardService dashboards,
        ManagerReportPageService reports,
        AppointmentOutcomesReportService outcomes,
        AuditService audit)
    {
        _dashboards = dashboards;
        _reports = reports;
        _outcomes = outcomes;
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

    // GET /Manager/Reports/AppointmentOutcomes?facilityId=1&from=2026-11-15&to=2026-12-15&practitionerId=2
    // Task B3: appointment outcomes report. Totals only — no patient-identifiable fields.
    [HttpGet("Reports/AppointmentOutcomes")]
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

        return View(model);
    }

}