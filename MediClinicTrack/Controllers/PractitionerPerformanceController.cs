using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

[Authorize(Roles = "Manager")]
public class PractitionerPerformanceController(PractitionerPerformanceService reports) : Controller
{
    [HttpGet("/Manager/Reports/PractitionerPerformance")]
    public async Task<IActionResult> Index(int? facilityId, int? practitionerId, string? from, string? to,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest();
        return View(await reports.GetAsync(facilityId, practitionerId, from, to, cancellationToken));
    }
}
