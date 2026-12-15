using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// US05 (task 5.1): the triage list. Receptionist only, like the rest of the reception area.
// Tasks 5.2/5.3 (Bokamoso, PR #30): confirm a request into an appointment.
// Task A1 (Bokamoso): decline a request with a fixed reason, from the confirm page.
[Authorize(Roles = "Receptionist")]
[Route("Reception/Triage")]
public class TriageController : Controller
{
    private readonly TriageService _triage;
    private readonly AuditService _audit;
    private readonly ConfirmationService _confirmation;

    public TriageController(TriageService triage, AuditService audit, ConfirmationService confirmation)
    {
        _triage = triage;
        _audit = audit;
        _confirmation = confirmation;
    }

    // Shown once on the list after a confirmation or a decline.
    [TempData]
    public string? StatusMessage { get; set; }

    // GET /Reception/Triage?facilityId=2&date=2026-12-10&page=1
    [HttpGet("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(int? facilityId, string? date, int page = 1)
    {
        var parsed = _triage.ParseDate(date);
        var model = await _triage.GetListAsync(facilityId, parsed, page);

        if (!string.IsNullOrWhiteSpace(date) && parsed is null)
            model.Notice = "That date was not understood, so the date filter was ignored.";

        // The success message from a confirmation reuses the list's existing notice line.
        if (!string.IsNullOrEmpty(StatusMessage))
            model.Notice = model.Notice is null ? StatusMessage : StatusMessage + " " + model.Notice;

        // The list shows patient names, so each page load is recorded once. The summary
        // holds only the filters: no names, reasons or reference numbers.
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
            await _audit.RecordAsync(actorId, AuditAction.TriageViewed, null, SummaryFor(model));

        return View(model);
    }

    // GET /Reception/Triage/Confirm/5?practitionerId=3&date=2026-12-10
    [HttpGet("Confirm/{id:int}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Confirm(int id, int? practitionerId, string? date)
    {
        var model = await _confirmation.GetPageAsync(id, practitionerId, date);
        if (model is null) return NotFound();

        // Task E3: opening this page shows the full reason for visit, so audit it.
        // Summary keeps only the internal request id: no names, reasons or reference numbers.
        // D-19: target user is the patient account so the audit can be traced back.
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
            await _audit.RecordAsync(actorId, AuditAction.ConfirmViewed,
                model.PatientApplicationUserId,
                $"Viewed confirm page for request #{id}");

        return View(model);
    }

    // POST /Reception/Triage/Confirm/5  (practitionerId, startTime = "2026-12-10T09:20")
    [HttpPost("Confirm/{id:int}")]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Confirm(int id, int practitionerId, string? startTime)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var outcome = await _confirmation.ConfirmAsync(id, practitionerId, startTime, actorId);

        if (outcome.Kind == ConfirmOutcomeKind.NotFound) return NotFound();

        if (outcome.Kind == ConfirmOutcomeKind.Confirmed)
        {
            StatusMessage = outcome.Message;
            return RedirectToAction(nameof(Index));
        }

        // Not saved: show the page again with fresh free slots for the same practitioner and day.
        var day = ConfirmationService.ParseSlot(startTime)?.ToString("yyyy-MM-dd");
        var model = await _confirmation.GetPageAsync(id, practitionerId, day);
        if (model is null) return NotFound();
        model.ErrorMessage = outcome.Message;
        return View(model);
    }

    // POST /Reception/Triage/Decline/5  (declineReason = one of DeclineReasons.All)
    [HttpPost("Decline/{id:int}")]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Decline(int id, string? declineReason)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var outcome = await _triage.DeclineRequestAsync(id, declineReason, actorId);

        if (outcome.Kind == DeclineOutcomeKind.NotFound) return NotFound();

        if (outcome.Kind == DeclineOutcomeKind.Declined)
        {
            StatusMessage = outcome.Message;
            return RedirectToAction(nameof(Index));
        }

        // Not saved: show the confirm page again with the message. A wrong reason is shown
        // next to the dropdown; anything else (already handled, changed by someone else) at the top.
        var model = await _confirmation.GetPageAsync(id, null, null);
        if (model is null) return NotFound();
        if (outcome.Kind == DeclineOutcomeKind.InvalidReason)
            model.DeclineError = outcome.Message;
        else
            model.ErrorMessage = outcome.Message;
        return View(nameof(Confirm), model);
    }

    private static string SummaryFor(TriageListViewModel model)
    {
        var parts = new List<string>();
        if (model.FacilityId is int f) parts.Add($"facility {f}");
        if (model.Date is DateOnly d) parts.Add($"date {d:yyyy-MM-dd}");
        return parts.Count == 0
            ? "Viewed the triage list (no filters)"
            : $"Viewed the triage list ({string.Join(", ", parts)})";
    }
}
