using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Controllers
{
    [Authorize(Roles = "Receptionist")]
    [Route("Reception/Appointments")]
    public sealed class AppointmentCancellationController : Controller
    {
        private readonly ApplicationDbContext _context;

        private readonly AppointmentCancellationService _service;

        public AppointmentCancellationController(
            ApplicationDbContext context,
            AppointmentCancellationService service)
        {
            _context = context;
            _service = service;
        }

        [HttpGet("{id:int}/Cancel")]
        public async Task<IActionResult> Cancel(
            int id,
            CancellationToken cancellationToken)
        {
            var model = await BuildViewModelAsync(
                id,
                cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            if (model.Status != AppointmentStatuses.Scheduled)
            {
                return Conflict(
                    "Only scheduled appointments can be cancelled.");
            }

            return View(model);
        }

        [HttpPost("{id:int}/Cancel")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(
            int id,
            CancelAppointmentViewModel model,
            CancellationToken cancellationToken)
        {
            if (id != model.Input.AppointmentId)
            {
                return BadRequest();
            }

            var actorUserId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(actorUserId))
            {
                return Forbid();
            }

            if (!ModelState.IsValid)
            {
                return await RedisplayAsync(
                    id,
                    model.Input.Reason,
                    cancellationToken);
            }

            var result = await _service.CancelAsync(
                id,
                model.Input.Reason,
                actorUserId,
                cancellationToken);

            if (result.NotFound)
            {
                return NotFound();
            }

            if (!result.Success)
            {
                ModelState.AddModelError(
                    string.Empty,
                    result.Message);

                return await RedisplayAsync(
                    id,
                    model.Input.Reason,
                    cancellationToken);
            }

            TempData["SuccessMessage"] = result.Message;

            return RedirectToAction(
                "Index",
                "Schedule");
        }

        private async Task<CancelAppointmentViewModel?>
            BuildViewModelAsync(
                int appointmentId,
                CancellationToken cancellationToken)
        {
            return await _context.Appointments
                .AsNoTracking()
                .Where(a => a.Id == appointmentId)
                .Select(a => new CancelAppointmentViewModel
                {
                    Input = new CancelAppointmentInput
                    {
                        AppointmentId = a.Id
                    },

                    StartTime = a.StartTime,

                    EndTime = a.EndTime,

                    Status = a.Status
                })
                .SingleOrDefaultAsync(cancellationToken);
        }

        private async Task<IActionResult> RedisplayAsync(
            int appointmentId,
            string reason,
            CancellationToken cancellationToken)
        {
            var model = await BuildViewModelAsync(
                appointmentId,
                cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            model.Input.Reason = reason;

            return View("Cancel", model);
        }
    }
}