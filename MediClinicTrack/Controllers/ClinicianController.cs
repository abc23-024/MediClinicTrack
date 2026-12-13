using System.Security.Claims;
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
    private readonly ClinicianDayService _day;

    public ClinicianController(StaffDashboardService dashboards, ClinicianDayService day)
    {
        _dashboards = dashboards;
        _day = day;
    }

    // GET /Clinician?date=2026-12-13. Shows patient names and reasons, so never cached.
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? date)
    {
        var model = await _dashboards.GetClinicianAsync();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        model.Day = await _day.OpenDayAsync(userId, _day.ParseDateOrToday(date));
        return View(model);
    }
}
