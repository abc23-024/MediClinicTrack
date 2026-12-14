using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Task C3: reception books follow-ups requested by clinicians. Receptionist only, like the
// rest of the reception area. Every page shows patient names, so none is ever cached.
[Authorize(Roles = "Receptionist")]
[Route("Reception/FollowUps")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class FollowUpsController : Controller
{
    private readonly FollowUpBookingService _followUps;

    public FollowUpsController(FollowUpBookingService followUps) => _followUps = followUps;

    // Shown once on the list after a booking. Holds no patient name.
    [TempData]
    public string? StatusMessage { get; set; }

    // GET /Reception/FollowUps. Audited once per load.
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var model = await _followUps.OpenListAsync(UserId);
        model.StatusMessage = StatusMessage;
        return View(model);
    }

    // GET /Reception/FollowUps/Book/5?practitionerId=3&date=2026-12-20
    [HttpGet("Book/{id:int}")]
    public async Task<IActionResult> Book(int id, int? practitionerId, string? date)
    {
        var model = await _followUps.GetPageAsync(id, practitionerId, date);
        return model is null ? NotFound() : View(model);
    }

    // POST /Reception/FollowUps/Book/5  (practitionerId, startTime = "2026-12-20T09:20")
    [HttpPost("Book/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Book(int id, int practitionerId, string? startTime)
    {
        var outcome = await _followUps.BookAsync(id, practitionerId, startTime, UserId);

        if (outcome.Kind == FollowUpBookOutcomeKind.NotFound) return NotFound();

        if (outcome.Kind == FollowUpBookOutcomeKind.Booked)
        {
            StatusMessage = outcome.Message;
            return RedirectToAction(nameof(Index));
        }

        // Not booked: show the page again with fresh free times for the same practitioner and day.
        var day = ConfirmationService.ParseSlot(startTime)?.ToString("yyyy-MM-dd");
        var model = await _followUps.GetPageAsync(id, practitionerId, day);
        if (model is null) return NotFound();
        model.ErrorMessage = outcome.Message;
        return View(model);
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
