using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// GET /Dashboard: where the login page sends everyone. It only forwards each
// signed-in user to the dashboard for their role. The real role check happens
// again on that dashboard's own controller.
[Authorize]
public class DashboardController : Controller
{
    public IActionResult Index()
    {
        if (User.IsInRole("Admin"))
            return RedirectToAction("Index", "Admin");
        if (User.IsInRole("Manager"))
            return RedirectToAction("Index", "Manager");
        if (User.IsInRole("Clinician"))
            return RedirectToAction("Index", "Clinician");
        if (User.IsInRole("Receptionist"))
            return RedirectToAction("Index", "Reception");
        if (User.IsInRole("Patient"))
            return RedirectToAction("Index", "Patient");

        // Accounts with no role (should not happen, but old test accounts may exist):
        // show a holding page with a sign-out button. Don't redirect to Home: Home sends
        // signed-in users back to /Dashboard, which would loop forever.
        return View("NotReady");
    }
}
