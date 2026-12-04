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

    public ManagerController(StaffDashboardService dashboards) => _dashboards = dashboards;

    // GET /Manager
    public async Task<IActionResult> Index()
    {
        return View(await _dashboards.GetManagerAsync());
    }
}
