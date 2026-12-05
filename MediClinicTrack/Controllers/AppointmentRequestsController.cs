using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Data;
using MediClinicTrack.Models;

namespace MediClinicTrack.Controllers
{
    [Authorize(Roles = "Patient")]
    public class AppointmentRequestsController : Controller
    {
        private readonly ApplicationDbContext _db;

        public AppointmentRequestsController(ApplicationDbContext db)
        {
            _db = db;
        }

        // Task 2.5: the patient's own requests, newest first.
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var requests = await _db.AppointmentRequests
                .Include(r => r.Facility)
                .Where(r => r.Patient.ApplicationUserId == userId)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();
            return View(requests);
        }

        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var model = new AppointmentRequestInput();
            await LoadFacilitiesAsync(model);
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(AppointmentRequestInput model)
        {
            await LoadFacilitiesAsync(model);

            // Rule: the date must not be in the past.
            if (model.TargetDate.HasValue && model.TargetDate.Value < DateOnly.FromDateTime(DateTime.Today))
                ModelState.AddModelError(nameof(model.TargetDate), "The date cannot be in the past.");

            // Rule: only an active facility can be chosen.
            if (model.FacilityId.HasValue &&
                !await _db.Facilities.AnyAsync(f => f.Id == model.FacilityId.Value && f.IsActive))
                ModelState.AddModelError(nameof(model.FacilityId), "Please choose a facility from the list.");

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var patient = await _db.Patients.FirstOrDefaultAsync(p => p.ApplicationUserId == userId);
            if (patient is null)
                ModelState.AddModelError(string.Empty, "We could not find your patient record.");

            if (!ModelState.IsValid)
                return View(model);

            var request = new AppointmentRequest
            {
                TrackingReference = await NewReferenceAsync(),
                Status = "Pending Review",
                FacilityId = model.FacilityId!.Value,
                TargetDate = model.TargetDate!.Value,
                Symptoms = model.Reason.Trim(),
                PatientId = patient!.Id,
                CreatedAt = DateTime.UtcNow
            };
            _db.AppointmentRequests.Add(request);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Submitted), new { reference = request.TrackingReference });
        }

        // Shows the tracking reference. A patient can only open their own request.
        [HttpGet]
        public async Task<IActionResult> Submitted(string reference)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var request = await _db.AppointmentRequests
                .Include(r => r.Facility)
                .FirstOrDefaultAsync(r => r.TrackingReference == reference
                                          && r.Patient.ApplicationUserId == userId);
            if (request is null) return NotFound();
            return View(request);
        }

        private async Task LoadFacilitiesAsync(AppointmentRequestInput model)
        {
            model.Facilities = await _db.Facilities
                .Where(f => f.IsActive)
                .OrderBy(f => f.Name)
                .Select(f => new SelectListItem(f.Name, f.Id.ToString()))
                .ToListAsync();
        }

        // Example: MCT-20261204-K7P2QX. Letters that look alike (O, 0, I, 1) are left out.
        private async Task<string> NewReferenceAsync()
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            while (true)
            {
                var suffix = new string(Enumerable.Range(0, 6)
                    .Select(_ => chars[Random.Shared.Next(chars.Length)]).ToArray());
                var reference = $"MCT-{DateTime.UtcNow:yyyyMMdd}-{suffix}";
                if (!await _db.AppointmentRequests.AnyAsync(r => r.TrackingReference == reference))
                    return reference;
            }
        }
    }
}