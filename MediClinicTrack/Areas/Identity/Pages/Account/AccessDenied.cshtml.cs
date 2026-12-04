using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MediClinicTrack.Areas.Identity.Pages.Account
{
    // Replaces ASP.NET Identity's built-in AccessDenied page so it matches the other sign-in screens.
    [AllowAnonymous]
    public class AccessDeniedModel : PageModel
    {
        public void OnGet()
        {
        }
    }
}
