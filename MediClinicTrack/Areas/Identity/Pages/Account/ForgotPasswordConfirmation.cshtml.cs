using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MediClinicTrack.Areas.Identity.Pages.Account
{
    // Replaces ASP.NET Identity's built-in ForgotPasswordConfirmation page so it matches the other sign-in screens.
    [AllowAnonymous]
    public class ForgotPasswordConfirmationModel : PageModel
    {
        public void OnGet()
        {
        }
    }
}
