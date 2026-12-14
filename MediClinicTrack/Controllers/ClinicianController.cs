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
    private readonly FollowUpService _followUps;

    public ClinicianController(StaffDashboardService dashboards, ClinicianDayService day, FollowUpService followUps)
    {
        _dashboards = dashboards;
        _day = day;
        _followUps = followUps;
    }

    // Shown once on the day after recording an outcome. Holds no patient name.
    [TempData]
    public string? StatusMessage { get; set; }

    // GET /Clinician?date=2026-12-13. Shows patient names and reasons, so never cached.
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? date)
    {
        var model = await BuildDashboardAsync(date);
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
        return BackToDay(date);
    }

    // POST /Clinician/RequestFollowUp/5 (task C2). dueBy = yyyy-MM-dd, note = optional text
    // for reception. date = the day to go back to.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RequestFollowUp(int id, string? dueBy, string? note, string? date)
    {
        var result = await _followUps.RequestAsync(id, dueBy, note, UserId);
        switch (result.Kind)
        {
            case FollowUpRequestKind.NotFound:
                return NotFound();

            case FollowUpRequestKind.Invalid:
                // Show the day again with what was typed and the errors next to the fields.
                var model = await BuildDashboardAsync(date);
                model.Day.FollowUpForm = new FollowUpFormState
                {
                    AppointmentId = id,
                    DueBy = dueBy,
                    Note = note,
                    DueByError = result.DueByError,
                    NoteError = result.NoteError
                };
                return View(nameof(Index), model);

            default:
                StatusMessage = result.Message;
                return BackToDay(date);
        }
    }

    private async Task<ClinicianDashboardViewModel> BuildDashboardAsync(string? date)
    {
        var model = await _dashboards.GetClinicianAsync();
        model.Day = await _day.OpenDayAsync(UserId, _day.ParseDateOrToday(date));
        model.FollowUps = await _followUps.ForClinicianAsync(UserId);
        return model;
    }

    private IActionResult BackToDay(string? date) =>
        RedirectToAction(nameof(Index), new { date = _day.ParseDateOrToday(date).ToString("yyyy-MM-dd") });

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
