using System.Globalization;
using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Task A4: reception moves a scheduled appointment to another free slot. Receptionist only,
// like the rest of the reception area. The page shows a patient name, so it is never cached.
[Authorize(Roles = "Receptionist")]
[Route("Reception/Appointments/{id:int}/Reschedule")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RescheduleController : Controller
{
    private readonly ReschedulingService _rescheduling;

    public RescheduleController(ReschedulingService rescheduling) => _rescheduling = rescheduling;

    // Shown once on the schedule after a move (ScheduleController reads the same key).
    [TempData(Key = "ScheduleMessage")]
    public string? ScheduleMessage { get; set; }

    // GET /Reception/Appointments/5/Reschedule?practitionerId=3&date=2026-12-20
    [HttpGet("")]
    public async Task<IActionResult> Index(int id, int? practitionerId, string? date)
    {
        // Writes one RescheduleViewed audit row when the page is shown (none for a 404).
        var model = await _rescheduling.OpenPageAsync(id, practitionerId, date, UserId);
        return model is null ? NotFound() : View(model);
    }

    // POST /Reception/Appointments/5/Reschedule  (practitionerId, startTime = "2026-12-20T09:20")
    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(int id, int practitionerId, string? startTime)
    {
        var outcome = await _rescheduling.RescheduleAsync(id, practitionerId, startTime, UserId);

        if (outcome.Kind == RescheduleOutcomeKind.NotFound) return NotFound();

        if (outcome.Kind == RescheduleOutcomeKind.Rescheduled)
        {
            ScheduleMessage = outcome.Message;
            return RedirectToAction("Index", "Schedule",
                new { date = outcome.NewDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        // Not moved: show the page again with fresh free times for the same practitioner and day.
        // Showing it again shows the patient's details again, so it is audited like the GET.
        var day = ConfirmationService.ParseSlot(startTime)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var model = await _rescheduling.OpenPageAsync(id, practitionerId, day, UserId);
        if (model is null) return NotFound();
        model.ErrorMessage = outcome.Message;
        return View(model);
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
