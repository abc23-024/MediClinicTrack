using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// B4: the reports catalogue. Manager only. It shows no patient data, so it writes no audit
// entry. The report pages behind it audit their own views.
[Authorize(Roles = "Manager")]
[Route("Manager/Reports")]
public class ManagerReportsController : Controller
{
    private readonly ReportFilterService _filters;

    public ManagerReportsController(ReportFilterService filters) => _filters = filters;

    // GET /Manager/Reports?facilityId=1&from=2026-11-15&to=2026-12-14&practitionerId=3
    [HttpGet("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(
        int? facilityId, string? from, string? to, int? practitionerId, CancellationToken cancellationToken)
    {
        var filters = await _filters.BuildAsync(facilityId, from, to, practitionerId,
            Url.Content("~/Manager/Reports"), showPractitioner: true, cancellationToken);

        return View(new ReportCatalogueViewModel
        {
            Filters = filters,
            Entries = ReportCatalogue.All.Where(e => e.IsBuilt).ToList()
        });
    }
}