using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MediClinicTrack.Areas.Identity.Pages.Account
{
    // Self-registration is switched off. Patients are registered by a Receptionist
    // (/Reception/Register) and staff by an Admin.
    //
    // Keep this file: if it is deleted, ASP.NET Identity's built-in Register page
    // comes back and anyone could create an account again.
    [AllowAnonymous]
    public class RegisterModel : PageModel
    {
        public IActionResult OnGet() => NotFound();

        public IActionResult OnPost() => NotFound();
    }
}
