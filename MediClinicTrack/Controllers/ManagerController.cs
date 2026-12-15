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

    public ManagerController(StaffDashboardService dashboards, ManagerReportPageService reports)
    {
        _dashboards = dashboards;
        _reports = reports;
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
}
