using System.Security.Claims;
using MediClinicTrack.Models;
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

    // Shown once on the day after recording an outcome. Holds no patient name.
    [TempData]
    public string? StatusMessage { get; set; }

    // GET /Clinician?date=2026-12-13. Shows patient names and reasons, so never cached.
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? date)
    {
        var model = await _dashboards.GetClinicianAsync();
        model.Day = await _day.OpenDayAsync(UserId, _day.ParseDateOrToday(date));
        model.Day.StatusMessage = StatusMessage;
        return View(model);
    }

    // POST /Clinician/RecordOutcome/5 (task B3). outcome = "Completed" (Attended) or
    // "Missed" (Did not attend). date = the day to go back to.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordOutcome(int id, string? outcome, string? date)
    {
        var result = await _day.RecordOutcomeAsync(id, outcome ?? "", UserId);
        if (result.Kind == OutcomeResultKind.NotFound)
            return NotFound();

        StatusMessage = result.Message;
        return RedirectToAction(nameof(Index), new { date = _day.ParseDateOrToday(date).ToString("yyyy-MM-dd") });
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
