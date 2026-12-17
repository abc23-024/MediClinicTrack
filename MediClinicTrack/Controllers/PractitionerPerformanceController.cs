using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

[Authorize(Roles = "Manager")]
public class PractitionerPerformanceController(PractitionerPerformanceService reports, AuditService audit) : Controller
{
    [HttpGet("/Manager/Reports/PractitionerPerformance")]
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
}
