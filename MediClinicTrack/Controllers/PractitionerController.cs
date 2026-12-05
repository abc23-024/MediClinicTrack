using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MediClinicTrack.Models;
using MediClinicTrack.Services;

namespace MediClinicTrack.Controllers
{
    // US03 Task 3.2: practitioners and their working hours. The role check runs on the server
    // for every action here: other roles get Access denied, signed-out users go to the login page.
    // The rules (active facility, overlapping hours...) live in PractitionerService.
    [Authorize(Roles = "Manager, Admin")]
    public class PractitionerController : Controller
    {
        private readonly PractitionerService _practitioners;

        public PractitionerController(PractitionerService practitioners)
        {
            _practitioners = practitioners;
        }

        // GET /Practitioner
        public async Task<IActionResult> Index()
        {
            return View(await BuildIndexAsync(new CreatePractitionerViewModel()));
        }

        // POST /Practitioner/Create. Form fields are named Form.FullName / Form.Specialty / Form.FacilityId.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind(Prefix = nameof(PractitionerIndexViewModel.Form))] CreatePractitionerViewModel model)
        {
            if (ModelState.IsValid)
            {
                var result = await _practitioners.CreateAsync(model);
                if (result.Succeeded)
                    return RedirectToAction(nameof(Index));
                AddErrors(result);
            }

            // Show the page again with the typed values and the error next to the field.
            return View("Index", await BuildIndexAsync(model));
        }

        // POST /Practitioner/Deactivate/5. Practitioners are switched off, never deleted.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Deactivate(int id)
        {
            if (!await _practitioners.DeactivateAsync(id))
                return NotFound();
            return RedirectToAction(nameof(Index));
        }

        // GET /Practitioner/Hours/5
        public async Task<IActionResult> Hours(int id)
        {
            var page = await _practitioners.HoursPageAsync(id, new AddWorkingHoursViewModel());
            return page == null ? NotFound() : View(page);
        }

        // POST /Practitioner/AddHours/5. Form fields are named Form.DayOfWeek / Form.StartTime / ...
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddHours(int id, [Bind(Prefix = nameof(WorkingHoursPageViewModel.Form))] AddWorkingHoursViewModel model)
        {
            // Unknown practitioner: 404 before looking at the form at all.
            var page = await _practitioners.HoursPageAsync(id, model);
            if (page == null)
                return NotFound();

            if (ModelState.IsValid)
            {
                var result = await _practitioners.AddHoursAsync(id, model);
                if (result.Succeeded)
                    return RedirectToAction(nameof(Hours), new { id });
                AddErrors(result);
            }

            return View("Hours", page);
        }

        // GET /Practitioner/RemoveHours/5?hoursId=12. The "are you sure?" page: it changes
        // nothing. A plain page instead of a JavaScript popup, so it works by keyboard and screen reader.
        public async Task<IActionResult> RemoveHours(int id, int hoursId)
        {
            var page = await _practitioners.RemoveHoursPageAsync(id, hoursId);
            return page == null ? NotFound() : View(page);
        }

        // POST /Practitioner/RemoveHours/5 (hoursId in the form): the "Yes, remove" button.
        // 404 if the row doesn't exist or belongs to a different practitioner.
        [HttpPost]
        [ValidateAntiForgeryToken]
        [ActionName(nameof(RemoveHours))]
        public async Task<IActionResult> RemoveHoursConfirmed(int id, int hoursId)
        {
            if (!await _practitioners.RemoveHoursAsync(id, hoursId))
                return NotFound();
            return RedirectToAction(nameof(Hours), new { id });
        }

        private async Task<PractitionerIndexViewModel> BuildIndexAsync(CreatePractitionerViewModel form) => new()
        {
            Practitioners = await _practitioners.ListAsync(),
            ActiveFacilities = await _practitioners.ActiveFacilitiesAsync(),
            Form = form
        };

        // Service errors use field names like "EndTime"; the form fields are "Form.EndTime".
        private void AddErrors(ServiceResult result)
        {
            foreach (var (field, message) in result.Errors)
                ModelState.AddModelError(field == "" ? "" : "Form." + field, message);
        }
    }
}
