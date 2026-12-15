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
        private readonly ClinicTime _clock;

        public AppointmentCancellationController(
            ApplicationDbContext context,
            AppointmentCancellationService service, ClinicTime clock)
        {
            _context = context;
            _service = service;
            _clock = clock;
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

            if (model.Status != AppointmentStatuses.Scheduled || model.StartTime <= _clock.GetLocalNow())
            {
                return View("Unavailable", model);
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
            var appointment = await BuildViewModelAsync(id, cancellationToken);

            return RedirectToAction(
                "Index",
                "Schedule", new { date = appointment?.StartTime.ToString("yyyy-MM-dd") });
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

            if (model.Status != AppointmentStatuses.Scheduled || model.StartTime <= _clock.GetLocalNow())
                return View("Unavailable", model);

            model.Input.Reason = reason;

            return View("Cancel", model);
        }
    }
}