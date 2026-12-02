using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MediClinicTrack.Models;

namespace MediClinicTrack.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;

    public HomeController(ILogger<HomeController> logger)
    {
        _logger = logger;
    }

    // GET / : there is no public landing page. Signed-out visitors go straight to the login
    // screen; signed-in users go to their own dashboard (DashboardController picks it by role).
    public IActionResult Index()
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToAction("Index", "Dashboard");

        return RedirectToPage("/Account/Login", new { area = "Identity" });
    }

    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
