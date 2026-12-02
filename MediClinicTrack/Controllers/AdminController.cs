using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediClinicTrack.Controllers;

// Admin area. The role check runs on the server for every action in this controller:
// other roles get Access denied, signed-out users are sent to the login page.
[Authorize(Roles = "Admin")]
public class AdminController : Controller
{
    private readonly AdminDashboardService _dashboard;
    private readonly StaffAccountService _staff;

    public AdminController(AdminDashboardService dashboard, StaffAccountService staff)
    {
        _dashboard = dashboard;
        _staff = staff;
    }

    // Shown once at the top of the dashboard after an account change.
    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    // GET /Admin
    public async Task<IActionResult> Index()
    {
        ViewData["StatusMessage"] = StatusMessage;
        ViewData["ErrorMessage"] = ErrorMessage;
        return View(await _dashboard.GetAsync());
    }

    // GET /Admin/ChangeRole/{id}
    [HttpGet]
    public async Task<IActionResult> ChangeRole(string id)
    {
        var model = await _staff.GetChangeRoleViewAsync(id, CurrentUserId());
        if (model is null)
            return NotFound();

        ViewData["Roles"] = StaffAccountService.StaffRoles;
        return View(model);
    }

    // POST /Admin/ChangeRole/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeRole(string id, ChangeRoleViewModel input)
    {
        if (!ModelState.IsValid)
            return await ChangeRole(id);

        var result = await _staff.ChangeRoleAsync(id, input.NewRole, CurrentUserId());
        if (result.Succeeded)
        {
            StatusMessage = result.Message;
            return RedirectToAction(nameof(Index));
        }

        var model = await _staff.GetChangeRoleViewAsync(id, CurrentUserId());
        if (model is null)
            return NotFound();
        ModelState.AddModelError(nameof(input.NewRole), result.Message);
        ViewData["Roles"] = StaffAccountService.StaffRoles;
        return View(model);
    }

    // GET /Admin/EditDetails/{id}: title, first name and surname of a staff member.
    [HttpGet]
    public async Task<IActionResult> EditDetails(string id)
    {
        var model = await _staff.GetEditDetailsViewAsync(id);
        return model is null ? NotFound() : View(model);
    }

    // POST /Admin/EditDetails/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditDetails(string id, EditStaffDetailsViewModel input)
    {
        if (ModelState.IsValid)
        {
            var (result, message) = await _staff.UpdateDetailsAsync(id, input, CurrentUserId());
            if (result.Succeeded)
            {
                StatusMessage = message;
                return RedirectToAction(nameof(Index));
            }
            foreach (var (field, error) in result.Errors)
                ModelState.AddModelError(field, error);
        }

        // Show the form again with what they typed, plus the fixed details from the database.
        var current = await _staff.GetEditDetailsViewAsync(id);
        if (current is null)
            return NotFound();
        input.UserId = current.UserId;
        input.Email = current.Email;
        input.Role = current.Role;
        return View(input);
    }

    // GET /Admin/Accounts?show=All|ActiveStaff|WaitingToSetPassword|Deactivated
    // The list behind each dashboard tile. An unknown "show" value falls back to All.
    [HttpGet]
    public async Task<IActionResult> Accounts(AccountFilter show = AccountFilter.All)
    {
        if (!Enum.IsDefined(show))
            show = AccountFilter.All;
        return View(await _dashboard.GetAccountsAsync(show));
    }

    // GET /Admin/AuditLog: the latest account changes, newest first. Read-only.
    [HttpGet]
    public async Task<IActionResult> AuditLog([FromServices] AuditService audit)
    {
        return View(await audit.RecentAsync(AuditLogShown));
    }

    public const int AuditLogShown = 200;

    // GET /Admin/Roles: which role can open which part of the system.
    [HttpGet]
    public IActionResult Roles([FromServices] AccessMatrixService access)
    {
        return View(access.Build());
    }

    private string CurrentUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // POST /Admin/Deactivate/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Deactivate(string id) => SetActive(id, false);

    // POST /Admin/Reactivate/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Reactivate(string id) => SetActive(id, true);

    private async Task<IActionResult> SetActive(string id, bool isActive)
    {
        var currentAdminId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _staff.SetActiveAsync(id, isActive, currentAdminId);

        if (result.Succeeded)
            StatusMessage = result.Message;
        else
            ErrorMessage = result.Message;

        return RedirectToAction(nameof(Index));
    }

    // GET /Admin/CreateStaff
    [HttpGet]
    public IActionResult CreateStaff()
    {
        ViewData["Roles"] = StaffAccountService.StaffRoles;
        return View(new CreateStaffViewModel());
    }

    // POST /Admin/CreateStaff
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateStaff(CreateStaffViewModel input)
    {
        if (ModelState.IsValid)
        {
            var result = await _staff.CreateAsync(input, CurrentUserId());
            if (result.Succeeded)
            {
                StatusMessage = $"{input.Role} account created: {result.Email}.";
                return await MakeLinkAndShow(result.UserId!);
            }

            foreach (var (field, message) in result.Errors)
                ModelState.AddModelError(field, message);
        }

        ViewData["Roles"] = StaffAccountService.StaffRoles;
        return View(input);
    }

    // GET /Admin/SetupLink/{id}
    // Shows the set-password link ONCE (it travels in TempData and is never stored).
    // Reloading the page hides it; the Admin can make a new link instead.
    [HttpGet]
    public async Task<IActionResult> SetupLink(string id)
    {
        var link = TempData["SetupLink"] as string;
        // Stored as Unix seconds in text: TempData turns date-like text into DateTime on its
        // own, and cannot hold a long, so a plain digit string is the safe choice.
        var expires = TempData["SetupLinkExpires"] is string e
            ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(e, CultureInfo.InvariantCulture))
            : (DateTimeOffset?)null;
        ViewData["StatusMessage"] = StatusMessage;
        ViewData["ErrorMessage"] = ErrorMessage;

        var model = await _staff.GetSetupLinkViewAsync(id, link, expires);
        return model is null ? NotFound() : View(model);
    }

    // POST /Admin/NewSetupLink/{id}: a fresh 15-minute link; any older link stops working.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> NewSetupLink(string id) => MakeLinkAndShow(id);

    private async Task<IActionResult> MakeLinkAndShow(string userId)
    {
        var made = await _staff.CreateSetPasswordTokenAsync(userId, CurrentUserId());
        if (made is null)
        {
            ErrorMessage = "A link can only be made for an active staff account that has not set its password yet.";
            return RedirectToAction(nameof(SetupLink), new { id = userId });
        }

        TempData["SetupLink"] = Url.Page("/Account/SetPassword", pageHandler: null,
            values: new { area = "Identity", userId, code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(made.Value.Token)) },
            protocol: Request.Scheme);
        TempData["SetupLinkExpires"] = made.Value.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return RedirectToAction(nameof(SetupLink), new { id = userId });
    }
}
