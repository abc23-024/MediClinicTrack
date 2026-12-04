using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MediClinicTrack.Data;
using MediClinicTrack.Models;

namespace MediClinicTrack.Controllers
{
    // US03: facilities. The role check runs on the server for every action here:
    // other roles get Access denied, signed-out users are sent to the login page.
    [Authorize(Roles = "Manager, Admin")]
    public class FacilityController : Controller
    {
        private readonly ApplicationDbContext _context;

        public FacilityController(ApplicationDbContext context)
        {
            _context = context;
        }

        // GET /Facility
        public IActionResult Index()
        {
            return View(BuildPage(new CreateFacilityViewModel()));
        }

        // POST /Facility/Create. Form fields are named Form.Name / Form.Location.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create([Bind(Prefix = nameof(FacilityIndexViewModel.Form))] CreateFacilityViewModel model)
        {
            if (!ModelState.IsValid)
            {
                // Show the page again with the typed values and the error next to the field.
                return View("Index", BuildPage(model));
            }

            _context.Facilities.Add(new Facility
            {
                Name = model.Name.Trim(),
                Location = (model.Location ?? string.Empty).Trim(),
                IsActive = true
            });
            _context.SaveChanges();
            return RedirectToAction(nameof(Index));
        }

        // POST /Facility/Deactivate/5. Facilities are switched off, never deleted.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Deactivate(int id)
        {
            var facility = _context.Facilities.Find(id);
            if (facility == null)
            {
                return NotFound();
            }

            facility.IsActive = false;
            _context.SaveChanges();
            return RedirectToAction(nameof(Index));
        }

        private FacilityIndexViewModel BuildPage(CreateFacilityViewModel form) => new()
        {
            Facilities = _context.Facilities
                .OrderBy(f => f.Name)
                .Select(f => new FacilityRow(f.Id, f.Name, f.Location, f.IsActive))
                .ToList(),
            Form = form
        };
    }
}
