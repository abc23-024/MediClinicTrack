using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// US05 (task 5.1): the triage list. Receptionist only, like the rest of the reception area.
[Authorize(Roles = "Receptionist")]
[Route("Reception/Triage")]
public class TriageController : Controller
{
    private readonly TriageService _triage;
    private readonly AuditService _audit;

    public TriageController(TriageService triage, AuditService audit)
    {
        _triage = triage;
        _audit = audit;
    }

    // GET /Reception/Triage?facilityId=2&date=2026-12-10&page=1
    [HttpGet("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(int? facilityId, string? date, int page = 1)
    {
        var parsed = _triage.ParseDate(date);
        var model = await _triage.GetListAsync(facilityId, parsed, page);

        if (!string.IsNullOrWhiteSpace(date) && parsed is null)
            model.Notice = "That date was not understood, so the date filter was ignored.";

        // The list shows patient names, so each page load is recorded once. The summary
        // holds only the filters: no names, reasons or reference numbers.
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
            await _audit.RecordAsync(actorId, AuditAction.TriageViewed, null, SummaryFor(model));

        return View(model);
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