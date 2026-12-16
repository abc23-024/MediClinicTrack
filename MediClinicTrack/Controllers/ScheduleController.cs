using System.Security.Claims;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// US04: daily clinic schedule. Receptionist only, same as the rest of the reception area.
[Authorize(Roles = "Receptionist")]
[Route("Reception/Schedule")]
public class ScheduleController : Controller
{
    private readonly ScheduleService _schedule;
    private readonly AuditService _audit;

    public ScheduleController(ScheduleService schedule, AuditService audit)
    {
        _schedule = schedule;
        _audit = audit;
    }

    // Task A4: shown once after an appointment was moved. Holds no patient name.
    [TempData(Key = "ScheduleMessage")]
    public string? StatusMessage { get; set; }

    // GET /Reception/Schedule?date=2026-12-07
    [HttpGet("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? date)
    {
        var board = await _schedule.GetBoardAsync(_schedule.ParseDateOrToday(date));
        board.StatusMessage = StatusMessage;

        // The schedule shows patient names, so each page load is recorded once.
        // The summary holds only the date: no names, ID numbers or phone numbers.
        // Data below is the 5-second refresh and is deliberately NOT audited.
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is not null)
        {
            await _audit.RecordAsync(
                actorId,
                AuditAction.ScheduleViewed,
                null,
                $"Viewed the daily schedule for {board.Date:yyyy-MM-dd}");
        }

        return View(board);
    }

    // GET /Reception/Schedule/Data?date=2026-12-07
    // The 5-second refresh calls this. It returns only the tables, never cached
    // because it contains patient names.
    [HttpGet("Data")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Data(string? date)
    {
        var board = await _schedule.GetBoardAsync(_schedule.ParseDateOrToday(date));
        Response.Headers["X-Schedule-Generated"] = board.GeneratedAt.ToString("HH:mm:ss");
        return PartialView("_ScheduleTables", board);
    }
}