using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore; // For ToList()
using MediClinicTrack.Data;
using MediClinicTrack.Models; // For Facility and CreateFacilityViewModel
using System.Linq; // For ToList()

namespace MediClinicTrack.Controllers
{
    [Authorize(Roles = "Manager, Admin")]
    public class FacilityController : Controller
    {
        private readonly ApplicationDbContext _context;

        public FacilityController(ApplicationDbContext context)
        {
            _context = context;
        }

        public IActionResult Index()
        {
            var facilities = _context.Set<Facility>().ToList();
            return View(facilities);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(CreateFacilityViewModel model)
        {
            if (ModelState.IsValid)
            {
                var facility = new Facility
                {
                    Name = model.Name,
                    Location = model.Location,
                    IsActive = true 
                };
                _context.Set<Facility>().Add(facility);
                _context.SaveChanges();
                return RedirectToAction(nameof(Index));
            }
            
            var facilities = _context.Set<Facility>().ToList();
            return View("Index", facilities); 
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Deactivate(int id)
        {
            var facility = _context.Set<Facility>().Find(id);
            if (facility != null)
            {
                facility.IsActive = false;
                _context.SaveChanges();
            }
            return RedirectToAction(nameof(Index));
        }
    }
}