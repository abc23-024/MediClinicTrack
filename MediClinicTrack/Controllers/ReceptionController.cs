using System.Globalization;
using System.Security.Claims;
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
    private readonly PatientSearchService _search;
    private readonly AppointmentRequestService _requests;

    public ReceptionController(
        StaffDashboardService dashboards,
        PatientRegistrationService registration,
        PatientSearchService search,
        AppointmentRequestService requests)
    {
        _dashboards = dashboards;
        _registration = registration;
        _search = search;
        _requests = requests;
    }

    private string ActorId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // GET /Reception/Patients
    // The empty search page only. The search text can be a name, an ID number or an email, so it
    // must never travel in a URL (browser history, server logs, Referer): any ?q= is ignored here,
    // nothing is searched and nothing is audited.
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Patients()
    {
        return View(new PatientSearchViewModel());
    }

    // POST /Reception/Patients
    // Search by part of the name, exact ID number or exact email. Each search that runs is audited
    // with the number of results only (never the search text). The results are rendered straight
    // from the POST (no redirect), so the search text never reaches a URL.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Patients(string? q)
    {
        return View(await _search.SearchAsync(q, ActorId));
    }

    // GET /Reception/Patients/{patientId}/Request
    // The request form for a patient who phoned or walked in. Opening it shows the patient's name
    // and date of birth, so it is audited (ids only), also for a deactivated patient.
    [HttpGet("Reception/Patients/{patientId:int}/Request")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> BookForPatient(int patientId)
    {
        var patient = await _requests.OpenFormForPatientAsync(patientId, ActorId);
        if (patient is null) return NotFound();

        var input = new AppointmentRequestInput();
        await FillRequestFormAsync(input);
        return View(new BookForPatientViewModel { Patient = patient, Input = input });
    }

    // POST /Reception/Patients/{patientId}/Request
    // Uses the same input and the same service as the patient's own request, then goes straight
    // to the existing Confirm page. If the receptionist leaves there, the request simply stays
    // Pending in triage like any other.
    [HttpPost("Reception/Patients/{patientId:int}/Request")]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> BookForPatient(int patientId, [Bind(Prefix = "Input")] AppointmentRequestInput input)
    {
        var patient = await _requests.FindPatientForDeskAsync(patientId);
        if (patient is null) return NotFound();

        // A deactivated account: no request, whatever was typed.
        if (patient.IsActive && ModelState.IsValid)
        {
            var result = await _requests.SubmitForPatientAsync(patientId, input, ActorId);
            if (result.PatientNotFound) return NotFound();

            if (result.Succeeded)
                return RedirectToAction("Confirm", "Triage",
                    new { id = result.RequestId, date = input.TargetDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });

            // Field errors go next to their field ("Input.TargetDate"); others at the top.
            foreach (var (field, message) in result.Errors)
                ModelState.AddModelError(field.Length == 0 ? string.Empty : "Input." + field, message);
        }

        // Showing the form again (errors, or a deactivated patient) shows the name and date of
        // birth again, so it is audited exactly like opening it by GET (ids only).
        var shown = await _requests.OpenFormForPatientAsync(patientId, ActorId);
        if (shown is null) return NotFound();

        await FillRequestFormAsync(input);
        return View(new BookForPatientViewModel { Patient = shown, Input = input });
    }

    private async Task FillRequestFormAsync(AppointmentRequestInput input)
    {
        input.Facilities = await _requests.ActiveFacilitiesAsync();
        input.EarliestDate = _requests.Today;
        input.LatestDate = _requests.Today.AddDays(AppointmentRequestService.MaxDaysAhead);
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
