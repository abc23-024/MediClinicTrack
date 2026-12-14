using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MediClinicTrack.Models;
using MediClinicTrack.Services;

namespace MediClinicTrack.Controllers
{
    // US02 (tasks 2.2, 2.3, 2.5): a patient requests an appointment, gets a tracking
    // reference, and sees their own requests. Original by Munashe (PR #23); the rules
    // now live in AppointmentRequestService.
    [Authorize(Roles = "Patient")]
    public class AppointmentRequestsController : Controller
    {
        private readonly AppointmentRequestService _requests;

        public AppointmentRequestsController(AppointmentRequestService requests)
        {
            _requests = requests;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /AppointmentRequests: the patient's own requests, newest first (task 2.5).
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            return View(await _requests.ListForUserAsync(UserId));
        }

        // GET /AppointmentRequests/Create (task 2.2)
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var model = new AppointmentRequestInput();
            await FillFormAsync(model);
            return View(model);
        }

        // POST /AppointmentRequests/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(AppointmentRequestInput model)
        {
            if (ModelState.IsValid)
            {
                var result = await _requests.SubmitAsync(UserId, model);
                if (result.Succeeded)
                    return RedirectToAction(nameof(Submitted), new { reference = result.TrackingReference });

                foreach (var (field, message) in result.Errors)
                    ModelState.AddModelError(field, message);
            }

            await FillFormAsync(model);
            return View(model);
        }

        // GET /AppointmentRequests/Submitted?reference=... (task 2.3)
        // A patient can only open their own request; anyone else's gives 404.
        [HttpGet]
        public async Task<IActionResult> Submitted(string? reference)
        {
            var model = await _requests.FindForUserAsync(UserId, reference);
            return model is null ? NotFound() : View(model);
        }

        // GET /AppointmentRequests/Cancel?reference=... (task A2): the confirm step.
        [HttpGet]
        public async Task<IActionResult> Cancel(string? reference)
        {
            var model = await _requests.FindCancellableForUserAsync(UserId, reference);
            return model is null ? NotFound() : View(model);
        }

        // POST /AppointmentRequests/Cancel
        [HttpPost, ActionName("Cancel")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelConfirmed(string? reference)
        {
            var result = await _requests.CancelAsync(UserId, reference);
            if (result == CancelRequestResult.NotFound)
                return NotFound();

            TempData["Message"] = result == CancelRequestResult.Cancelled
                ? $"Request {reference} has been cancelled."
                : $"Request {reference} was not cancelled because it has changed. Check its status below.";
            return RedirectToAction(nameof(Index));
        }

        private async Task FillFormAsync(AppointmentRequestInput model)
        {
            model.Facilities = await _requests.ActiveFacilitiesAsync();
            model.EarliestDate = _requests.Today;
            model.LatestDate = _requests.Today.AddDays(AppointmentRequestService.MaxDaysAhead);
        }
    }
}