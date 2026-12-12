using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Data;
using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;


namespace MediClinicTrack.Controllers;

// US05 (task 5.1): the triage list. Receptionist only, like the rest of the reception area.
// Tasks 5.2/5.3 (Bokamoso, PR #30): confirm a request into an appointment.
[Authorize(Roles = "Receptionist")]
[Route("Reception/Triage")]
public class TriageController : Controller
{
    private readonly TriageService _triage;
    private readonly AuditService _audit;
    private readonly ConfirmationService _confirmation;
    private readonly ApplicationDbContext _context; // added for the relationship with ApplicationUser

    public TriageController(TriageService triage, AuditService audit, ConfirmationService confirmation, ApplicationDbContext context)
    {
        _triage = triage;
        _audit = audit;
        _confirmation = confirmation;
        _context = context; // added for the relationship with ApplicationUser
    }

    // Shown once on the list after a confirmation.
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
        return model is null ? NotFound() : View(model);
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

    // POST /Reception/Triage/Decline/5
    [HttpPost("Decline/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decline(int id, string declineReason)
    {
        var request = await _context.AppointmentRequests.FindAsync(id);
        if (request == null) return NotFound();

        // 1. Update the request status and save the reason
        request.Status = AppointmentRequestStatuses.Declined;
        request.DeclineReason = declineReason;
        _context.AppointmentRequests.Update(request);
        await _context.SaveChangesAsync();

        // 2. Log the action
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        await _audit.RecordAsync(
            actorId,
            AuditAction.RequestDeclined,
            null,
            $"Declined request {request.TrackingReference}. Reason: {declineReason}"
        );

        // 3. Show success message and reload the list
        StatusMessage = "Request successfully declined.";
        return RedirectToAction(nameof(Index));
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
