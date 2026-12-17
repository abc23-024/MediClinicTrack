using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

[Authorize(Roles = "Manager")]
public class PractitionerPerformanceController(
    PractitionerPerformanceService reports, ReportCsvExportService exports, AuditService audit) : Controller
{
    private const string PagePath = "/Manager/Reports/PractitionerPerformance";

    [HttpGet(PagePath)]
    public async Task<IActionResult> Index(int? facilityId, int? practitionerId, string? from, string? to,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest();
        var model = await reports.GetAsync(facilityId, practitionerId, from, to, cancellationToken);
        if (model.Error is null && model.Filters.Heading is not null)
        {
            var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (actorId is not null)
            {
                var scope = model.SelectedId is int id ? $"practitioner {id}" : "all practitioners";
                await audit.RecordAsync(actorId, AuditAction.ManagerReportViewed, null,
                    $"Viewed practitioner performance report for facility {model.Filters.FacilityId}, {scope}, {model.Filters.FromText} to {model.Filters.ToText}");
            }
        }
        return View(model);
    }

    // GET /Manager/Reports/PractitionerPerformance/Export?facilityId=1&from=...&to=...&practitionerId=2
    // One CSV row per practitioner, the same numbers as the table on the page.
    // Bad range, unknown facility or a practitioner from another facility: no file and no
    // audit row; back to the page with the same query, which shows its usual message.
    [HttpGet(PagePath + "/Export")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Export(int? facilityId, int? practitionerId, string? from, string? to,
        CancellationToken cancellationToken)
    {
        var file = ModelState.IsValid
            ? await exports.PractitionerPerformanceAsync(facilityId, practitionerId, from, to, cancellationToken)
            : null;
        if (file is null)
            return LocalRedirect(PagePath + Request.QueryString);

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
            await audit.RecordAsync(actorId, AuditAction.ManagerReportExported, null, file.AuditSummary);

        return File(file.Content, "text/csv; charset=utf-8", file.FileName);
    }
}
