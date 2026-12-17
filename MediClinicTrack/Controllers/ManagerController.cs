using System.Security.Claims;
using MediClinicTrack.Services;
using MediClinicTrack.Models; // or the correct namespace where AuditAction is defined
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

    public ManagerController(StaffDashboardService dashboards, ManagerReportPageService reports, AppointmentOutcomesReportService outcomes,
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
    [HttpGet("Reports/AppointmentOutcomes")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> AppointmentOutcomes(
   int? facilityId, string? from, string? to, int? practitionerId,
   CancellationToken cancellationToken)
    {
        var model = await _outcomes.GetAsync(facilityId, from, to, practitionerId, cancellationToken);

        // ManagerReportViewed comes from #58.
        // AuditAction and one label in AuditService.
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


