using System.Security.Claims;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Patient area (US05 5.4). The role check runs on the server for every action here:
// staff roles get Access denied, signed-out users are sent to the login page.
[Authorize(Roles = "Patient")]
public class PatientController : Controller
{
    private readonly PatientDashboardService _dashboard;

    public PatientController(PatientDashboardService dashboard) => _dashboard = dashboard;

    // GET /Patient: the signed-in patient's own dashboard. Whose data to show comes from
    // the login cookie, never from the URL, so there is no id to change.
    public async Task<IActionResult> Index()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        return View(await _dashboard.GetAsync(userId));
    }
}
