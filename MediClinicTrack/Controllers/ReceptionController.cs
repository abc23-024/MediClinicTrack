using System.Globalization;
using System.Text;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace MediClinicTrack.Controllers;

// Receptionist area. The role check runs on the server for every action here:
// other roles get Access denied, signed-out users are sent to the login page.
[Authorize(Roles = "Receptionist")]
public class ReceptionController : Controller
{
    private readonly StaffDashboardService _dashboards;
    private readonly PatientRegistrationService _registration;

    public ReceptionController(StaffDashboardService dashboards, PatientRegistrationService registration)
    {
        _dashboards = dashboards;
        _registration = registration;
    }

    // Shown once after a registration or a new link.
    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    // GET /Reception
    public async Task<IActionResult> Index()
    {
        ViewData["StatusMessage"] = StatusMessage;
        return View(await _dashboards.GetReceptionAsync());
    }

    // GET /Reception/Register
    [HttpGet]
    public IActionResult Register()
    {
        ViewData["IdTypes"] = PatientRegistrationService.IdTypes;
        return View(new RegisterPatientViewModel());
    }

    // POST /Reception/Register
    // On success, goes straight to the patient's one-time set-password link.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterPatientViewModel input)
    {
        if (ModelState.IsValid)
        {
            var result = await _registration.RegisterAsync(input);
            if (result.Succeeded)
            {
                StatusMessage = $"{input.FullName.Trim()} is registered. Send them the link below so they can set their password.";
                return await MakeLinkAndShow(result.UserId!);
            }

            foreach (var (field, message) in result.Errors)
                ModelState.AddModelError(field, message);
        }

        ViewData["IdTypes"] = PatientRegistrationService.IdTypes;
        return View(input);
    }

    // GET /Reception/PatientLink/{id}
    // Shows the set-password link ONCE (it travels in TempData and is never stored).
    // Reloading the page hides it; the Receptionist can make a new link instead.
    [HttpGet]
    public async Task<IActionResult> PatientLink(string id)
    {
        var link = TempData["PatientLink"] as string;
        var expires = TempData["PatientLinkExpires"] is string e
            ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(e, CultureInfo.InvariantCulture))
            : (DateTimeOffset?)null;
        ViewData["StatusMessage"] = StatusMessage;
        ViewData["ErrorMessage"] = ErrorMessage;

        var model = await _registration.GetLinkViewAsync(id, link, expires);
        return model is null ? NotFound() : View(model);
    }

    // POST /Reception/NewPatientLink/{id}: a fresh 15-minute link; any older link stops working.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> NewPatientLink(string id) => MakeLinkAndShow(id);

    private async Task<IActionResult> MakeLinkAndShow(string userId)
    {
        var made = await _registration.CreateSetPasswordTokenAsync(userId);
        if (made is null)
        {
            ErrorMessage = "A link can only be made for an active patient account that has not set its password yet.";
            return RedirectToAction(nameof(PatientLink), new { id = userId });
        }

        TempData["PatientLink"] = Url.Page("/Account/SetPassword", pageHandler: null,
            values: new { area = "Identity", userId, code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(made.Value.Token)) },
            protocol: Request.Scheme);
        TempData["PatientLinkExpires"] = made.Value.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return RedirectToAction(nameof(PatientLink), new { id = userId });
    }
}
