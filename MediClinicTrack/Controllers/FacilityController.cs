using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MediClinicTrack.Data;
using MediClinicTrack.Models;

namespace MediClinicTrack.Controllers
{
    // Only Managers and Admins can access this page!
    [Authorize(Roles = "Manager, Admin")]
    public class FacilityController : Controller
    {
        private readonly ApplicationDbContext _context;

        public FacilityController(ApplicationDbContext context)
        {
            _context = context;
        }

        // GET: /Facility
        public IActionResult Index()
        {
            var facilities = _context.Facilities.ToList();
            return View(facilities);
        }

        // POST: /Facility/Create
        [HttpPost]
        public IActionResult Create(Facility facility)
        {
            if (ModelState.IsValid)
            {
                _context.Facilities.Add(facility);
                _context.SaveChanges();
                return RedirectToAction(nameof(Index));
            }
            return View(facility);
        }
    }
}
