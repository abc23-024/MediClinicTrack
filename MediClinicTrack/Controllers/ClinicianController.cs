using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Clinician area. The role check runs on the server for every action here:
// other roles get Access denied, signed-out users are sent to the login page.
[Authorize(Roles = "Clinician")]
public class ClinicianController : Controller
{
    private readonly StaffDashboardService _dashboards;

    public ClinicianController(StaffDashboardService dashboards) => _dashboards = dashboards;

    // GET /Clinician
    public async Task<IActionResult> Index()
    {
        return View(await _dashboards.GetClinicianAsync());
    }
}
